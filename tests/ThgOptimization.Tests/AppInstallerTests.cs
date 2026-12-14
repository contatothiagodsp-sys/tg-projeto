using System.Diagnostics;
using System.IO;
using ThgOptimization.Infrastructure;
using Xunit;

namespace ThgOptimization.Tests;

public class AppInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thg-appinstaller-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    private static InstallableApp SampleApp() => new() { Name = "7-Zip", WingetId = "7zip.7zip" };

    private static AppInstaller.WingetFileProbe AppExecLinkProbe() =>
        new(Exists: true, IsDirectory: false, IsReparsePoint: true, ReparseTag: AppInstaller.IoReparseTagAppExecLink, AncestorHasReparse: false);

    private static AppInstaller.WingetFileProbe RegularFileProbe() =>
        new(Exists: true, IsDirectory: false, IsReparsePoint: false, ReparseTag: 0, AncestorHasReparse: false);

    private static SignatureInfo MsSigned() =>
        new(SignatureState.Valid, "CN=Microsoft Corporation, O=Microsoft Corporation", 0);

    [Fact]
    public async Task Elevado_executa_winget_sem_elevacao_e_usa_codigo_de_saida()
    {
        bool unelevatedCalled = false, directCalled = false;
        var res = await AppInstaller.InstallCoreAsync(
            SampleApp(), upgrade: false, CancellationToken.None,
            @"C:\fake\winget.exe", isElevated: true,
            _ => AppExecLinkProbe(),
            _ => throw new InvalidOperationException("Não deve exigir assinatura em AppExecLink."),
            (_, _, _) =>
            {
                unelevatedCalled = true;
                return Task.FromResult<(bool, int?, string?)>((true, 0, null));
            },
            (_, _, _, _, _) =>
            {
                directCalled = true;
                return Task.FromResult((0, ""));
            });

        Assert.True(unelevatedCalled);
        Assert.False(directCalled);
        Assert.True(res.Ok);
        Assert.Equal("Instalado.", res.Message);
    }

    [Fact]
    public async Task Elevado_quando_unelevated_falha_recusa_sem_cair_para_elevado()
    {
        bool directCalled = false;
        var res = await AppInstaller.InstallCoreAsync(
            SampleApp(), upgrade: false, CancellationToken.None,
            @"C:\fake\winget.exe", isElevated: true,
            _ => AppExecLinkProbe(),
            _ => MsSigned(),
            (_, _, _) => Task.FromResult<(bool, int?, string?)>((false, null, "Sem Explorer")),
            (_, _, _, _, _) =>
            {
                directCalled = true;
                return Task.FromResult((0, ""));
            });

        Assert.False(directCalled);
        Assert.False(res.Ok);
        Assert.Contains("sem administrador", res.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Elevado_quando_unelevated_nao_devolve_codigo_recusa_instalar()
    {
        bool directCalled = false;
        var res = await AppInstaller.InstallCoreAsync(
            SampleApp(), upgrade: false, CancellationToken.None,
            @"C:\fake\winget.exe", isElevated: true,
            _ => AppExecLinkProbe(),
            _ => MsSigned(),
            (_, _, _) => Task.FromResult<(bool, int?, string?)>((true, null, null)),
            (_, _, _, _, _) =>
            {
                directCalled = true;
                return Task.FromResult((0, ""));
            });

        Assert.False(directCalled);
        Assert.False(res.Ok);
        Assert.Contains("sem administrador", res.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Nao_elevado_executa_direto_com_appexeclink()
    {
        bool unelevatedCalled = false, directCalled = false, sawReparse = false;
        var res = await AppInstaller.InstallCoreAsync(
            SampleApp(), upgrade: false, CancellationToken.None,
            @"C:\fake\winget.exe", isElevated: false,
            _ => AppExecLinkProbe(),
            _ => MsSigned(),
            (_, _, _) =>
            {
                unelevatedCalled = true;
                return Task.FromResult<(bool, int?, string?)>((true, 0, null));
            },
            (_, _, isAppExecLink, _, _) =>
            {
                directCalled = true;
                sawReparse = isAppExecLink;
                return Task.FromResult((0, ""));
            });

        Assert.False(unelevatedCalled);
        Assert.True(directCalled);
        Assert.True(sawReparse);
        Assert.True(res.Ok);
    }

    [Theory]
    [InlineData(0xA000000Cu)] // IO_REPARSE_TAG_SYMLINK
    [InlineData(0xA0000003u)] // IO_REPARSE_TAG_MOUNT_POINT
    [InlineData(0x80000017u)] // outro tag qualquer
    [InlineData(0x00000000u)]
    public async Task Reparse_point_com_etiqueta_errada_e_recusado(uint badTag)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => AppInstaller.InstallCoreAsync(
            SampleApp(), upgrade: false, CancellationToken.None,
            @"C:\fake\winget.exe", isElevated: false,
            _ => new AppInstaller.WingetFileProbe(true, false, true, badTag, false),
            _ => MsSigned(),
            (_, _, _) => Task.FromResult<(bool, int?, string?)>((true, 0, null)),
            (_, _, _, _, _) => Task.FromResult((0, ""))));
    }

    [Fact]
    public void Arquivo_comum_exige_assinatura_microsoft()
    {
        var ex = Assert.Throws<InvalidDataException>(() => AppInstaller.VerifyWingetBinary(
            @"C:\fake\winget.exe",
            _ => RegularFileProbe(),
            _ => new SignatureInfo(SignatureState.Valid, "CN=Terceiro Qualquer", 0)));
        Assert.Contains("Microsoft", ex.Message);

        var ok = AppInstaller.VerifyWingetBinary(
            @"C:\fake\winget.exe",
            _ => RegularFileProbe(),
            _ => MsSigned());
        Assert.False(ok.IsReparsePoint);
    }

    [Fact]
    public void Caminho_em_pasta_com_juncao_ou_binario_sem_assinatura_real_e_recusado()
    {
        string target = Path.Combine(_root, "target");
        string junction = Path.Combine(_root, "WindowsApps");
        Directory.CreateDirectory(target);
        string exeInTarget = Path.Combine(target, "winget.exe");
        File.WriteAllBytes(exeInTarget, [0x4D, 0x5A]);

        using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        proc.WaitForExit(5000);
        Assert.Equal(0, proc.ExitCode);

        string exeThroughJunction = Path.Combine(junction, "winget.exe");
        Assert.Throws<InvalidDataException>(() => AppInstaller.VerifyWingetBinary(exeThroughJunction));
        Assert.Throws<InvalidDataException>(() => AppInstaller.VerifyWingetBinary(exeInTarget));
    }
}
