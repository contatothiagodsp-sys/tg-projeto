using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;

namespace ThgOptimization;

/// <summary>App do catálogo "Instalar apps" (pós-formatação), instalado pelo winget.</summary>
public sealed class InstallableApp : INotifyPropertyChanged
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string WingetId { get; init; } = "";
    /// <summary>Começo do nome em "Aplicativos instalados" (Painel de Controle), para saber se já está instalado.</summary>
    public string DisplayPrefix { get; init; } = "";
    public bool PreSelect { get; init; } = true;

    private bool _selected, _installed;
    private string _status = "";

    public bool Selected { get => _selected; set => Set(ref _selected, value); }
    public bool Installed
    {
        get => _installed;
        set { Set(ref _installed, value); OnChanged(nameof(CanSelect)); }
    }
    public bool CanSelect => !Installed;
    public string Status { get => _status; set => Set(ref _status, value); }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? p = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    private void Set<T>(ref T field, T value, [CallerMemberName] string? p = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnChanged(p);
    }
}

/// <summary>
/// Catálogo de apps essenciais e instalação silenciosa pelo winget (Gerenciador de Pacotes do Windows), que baixa
/// sempre a versão oficial mais recente do site do fabricante e confere o hash do instalador.
/// </summary>
public static class AppInstaller
{
    public static List<InstallableApp> Catalog() => new()
    {
        new() { Name = "Steam", Description = "Loja e biblioteca de jogos da Valve.", WingetId = "Valve.Steam", DisplayPrefix = "Steam" },
        new() { Name = "Google Chrome", Description = "Navegador do Google.", WingetId = "Google.Chrome", DisplayPrefix = "Google Chrome" },
        new() { Name = "Discord", Description = "Chat de voz e texto para jogar com os amigos.", WingetId = "Discord.Discord", DisplayPrefix = "Discord" },
        new() { Name = "ShareX", Description = "Captura de tela e gravação rápida, gratuita e sem anúncios.", WingetId = "ShareX.ShareX", DisplayPrefix = "ShareX" },
        new() { Name = "7-Zip", Description = "Compactador gratuito (zip, rar, 7z). Abre e cria arquivos compactados.", WingetId = "7zip.7zip", DisplayPrefix = "7-Zip" },
        new() { Name = "WinRAR", Description = "Compactador clássico (pago após o teste). Escolha ele ou o 7-Zip.", WingetId = "RARLab.WinRAR", DisplayPrefix = "WinRAR", PreSelect = false },
        new() { Name = "VLC", Description = "Player de vídeo e música que abre qualquer formato.", WingetId = "VideoLAN.VLC", DisplayPrefix = "VLC media player" },
    };

    public static string WingetPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");

    public static bool WingetAvailable => File.Exists(WingetPath);

    /// <summary>Nomes em "Aplicativos instalados" (máquina 64/32 bits e usuário atual).</summary>
    public static HashSet<string> InstalledNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const string path = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32),
                                             (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var root = baseKey.OpenSubKey(path);
                if (root == null) continue;
                foreach (var sub in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(sub);
                    if (k?.GetValue("DisplayName") is string n && !string.IsNullOrWhiteSpace(n)) names.Add(n.Trim());
                }
            }
            catch (Exception swallowed) { Infrastructure.AppLog.Debug("appinstaller", swallowed); }
        }
        return names;
    }

    public static void RefreshInstalled(IEnumerable<InstallableApp> apps)
    {
        var names = InstalledNames();
        foreach (var a in apps)
        {
            a.Installed = names.Any(n => string.Equals(n, a.DisplayPrefix, StringComparison.OrdinalIgnoreCase)
                                      || n.StartsWith(a.DisplayPrefix + " ", StringComparison.OrdinalIgnoreCase));
            if (a.Installed) a.Selected = false;
        }
    }

    internal static bool IsValidWingetId(string? id) =>
        !string.IsNullOrEmpty(id)
        && id.Length <= 128
        && System.Text.RegularExpressions.Regex.IsMatch(id, @"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z");

    internal const uint IoReparseTagAppExecLink = 0x8000001Bu;
    private const uint FileReadAttributes = 0x0080, Synchronize = 0x00100000;
    private const uint FileShareAll = 1 | 2 | 4;
    private const uint FileAttributeDirectory = 0x10, FileAttributeReparsePoint = 0x400;

    internal readonly record struct WingetFileProbe(bool Exists, bool IsDirectory, bool IsReparsePoint, uint ReparseTag, bool AncestorHasReparse);

    internal static unsafe WingetFileProbe ProbeWingetFile(string wingetPath)
    {
        if (!File.Exists(wingetPath) && !Directory.Exists(wingetPath))
            return default;
        string? parent = Path.GetDirectoryName(wingetPath);
        bool ancestorReparse = !string.IsNullOrEmpty(parent) && DduCleaner.PassesThroughReparse(parent);

        using var h = PInvoke.CreateFile(
            wingetPath,
            FileReadAttributes | Synchronize,
            (FILE_SHARE_MODE)FileShareAll,
            null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS,
            null);
        if (h.IsInvalid)
            return new WingetFileProbe(Exists: false, IsDirectory: false, IsReparsePoint: false, ReparseTag: 0, AncestorHasReparse: ancestorReparse);

        uint* buf = stackalloc uint[2]; // FILE_ATTRIBUTE_TAG_INFO: FileAttributes, ReparseTag
        if (!PInvoke.GetFileInformationByHandleEx(h, FILE_INFO_BY_HANDLE_CLASS.FileAttributeTagInfo, new Span<byte>(buf, 8)))
            return new WingetFileProbe(Exists: false, IsDirectory: false, IsReparsePoint: false, ReparseTag: 0, AncestorHasReparse: ancestorReparse);

        uint attrs = buf[0];
        return new WingetFileProbe(
            Exists: true,
            IsDirectory: (attrs & FileAttributeDirectory) != 0,
            IsReparsePoint: (attrs & FileAttributeReparsePoint) != 0,
            ReparseTag: buf[1],
            AncestorHasReparse: ancestorReparse);
    }

    internal static void VerifyWingetBinary(string wingetPath) =>
        VerifyWingetBinary(wingetPath, ProbeWingetFile, Infrastructure.BinaryTrust.Inspect);

    internal static WingetFileProbe VerifyWingetBinary(
        string wingetPath,
        Func<string, WingetFileProbe> fileProbe,
        Func<string, Infrastructure.SignatureInfo> sigProbe)
    {
        var info = fileProbe(wingetPath);
        if (!info.Exists)
            throw new FileNotFoundException("winget.exe não encontrado.", wingetPath);
        if (info.IsDirectory)
            throw new InvalidDataException("winget.exe aponta para uma pasta.");
        if (info.AncestorHasReparse)
            throw new InvalidDataException("O caminho do winget.exe atravessa um atalho/reparse point não confiável.");

        if (info.IsReparsePoint)
        {
            if (info.ReparseTag != IoReparseTagAppExecLink)
                throw new InvalidDataException($"winget.exe é um reparse point não confiável (etiqueta 0x{info.ReparseTag:X8}).");
            return info;
        }

        var sig = sigProbe(wingetPath);
        if (sig.State != Infrastructure.SignatureState.Valid
            || string.IsNullOrEmpty(sig.Subject)
            || !sig.Subject.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("winget.exe sem assinatura digital Microsoft válida.");
        return info;
    }

    /// <summary>Instala um app em silêncio. Retorna (ok, mensagem curta).</summary>
    public static Task<(bool Ok, string Message)> InstallAsync(InstallableApp app, CancellationToken ct, bool upgrade = false) =>
        InstallCoreAsync(
            app,
            upgrade,
            ct,
            WingetPath,
            SecureFolder.IsElevated,
            ProbeWingetFile,
            Infrastructure.BinaryTrust.Inspect,
            RunWingetUnelevatedAsync,
            RunWingetDirectAsync);

    internal static async Task<(bool Ok, string Message)> InstallCoreAsync(
        InstallableApp app,
        bool upgrade,
        CancellationToken ct,
        string wingetPath,
        bool isElevated,
        Func<string, WingetFileProbe> fileProbe,
        Func<string, Infrastructure.SignatureInfo> sigProbe,
        Func<string, string, CancellationToken, Task<(bool Started, int? ExitCode, string? Error)>> runUnelevated,
        Func<string, IReadOnlyList<string>, bool, Func<string, Infrastructure.SignatureInfo>, CancellationToken, Task<(int ExitCode, string Output)>> runDirect)
    {
        if (!IsValidWingetId(app.WingetId))
            return (false, "Identificador de pacote winget inválido.");
        var probe = VerifyWingetBinary(wingetPath, fileProbe, sigProbe);

        string[] argList =
        [
            upgrade ? "upgrade" : "install",
            "--id", app.WingetId,
            "--source", "winget",
            "-e", "--silent",
            "--accept-package-agreements",
            "--accept-source-agreements",
            "--disable-interactivity",
        ];

        if (isElevated)
        {
            var res = await runUnelevated(wingetPath, string.Join(' ', argList), ct).ConfigureAwait(false);
            if (!res.Started || res.ExitCode is not int unelevatedExit)
                return (false, "Não foi possível executar o winget sem privilégio de administrador. Abra o tHg Optimization sem administrador para instalar apps.");
            return InterpretExitCode(unelevatedExit, "");
        }

        var (exitCode, output) = await runDirect(wingetPath, argList, probe.IsReparsePoint, sigProbe, ct).ConfigureAwait(false);
        return InterpretExitCode(exitCode, output);
    }

    private static async Task<(bool Started, int? ExitCode, string? Error)> RunWingetUnelevatedAsync(string wingetPath, string flatArgs, CancellationToken ct)
    {
        var res = Unelevated.TryStart(wingetPath, flatArgs, null);
        if (!res.Started)
            return (false, null, res.Error);
        if (res.Process is null)
            return (true, null, null);
        using var p = res.Process;
        try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { /* o processo pode já ter saído */ } throw; }
        return (true, p.ExitCode, null);
    }

    private static Task<(int ExitCode, string Output)> RunWingetDirectAsync(
        string wingetPath,
        IReadOnlyList<string> argList,
        bool isAppExecLink,
        Func<string, Infrastructure.SignatureInfo> sigProbe,
        CancellationToken ct)
    {
        if (isAppExecLink)
            return StartAndCaptureAsync(wingetPath, argList, ct);

        return Infrastructure.VerifiedLaunch.RunAsync(
            wingetPath,
            (_, canonical) =>
            {
                var sig = sigProbe(canonical);
                if (sig.State != Infrastructure.SignatureState.Valid
                    || string.IsNullOrEmpty(sig.Subject)
                    || !sig.Subject.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("winget.exe sem assinatura digital Microsoft válida.");
                return Task.CompletedTask;
            },
            canonical => StartAndCaptureAsync(canonical, argList, ct),
            deleteRefused: false);
    }

    private static async Task<(int ExitCode, string Output)> StartAndCaptureAsync(string executablePath, IReadOnlyList<string> argList, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in argList) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Não foi possível iniciar o winget.");
        var outTask = p.StandardOutput.ReadToEndAsync(ct);
        var errTask = p.StandardError.ReadToEndAsync(ct);
        try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { /* o processo pode já ter saído */ } throw; }
        string output = await outTask + await errTask;
        return (p.ExitCode, output);
    }

    private static (bool Ok, string Message) InterpretExitCode(int exitCode, string output) => exitCode switch
    {
        0 => (true, "Instalado."),
        unchecked((int)0x8A15002B) or unchecked((int)0x8A150061) => (true, "Já estava instalado."),
        unchecked((int)0x8A150014) => (false, "Pacote não encontrado no winget."),
        unchecked((int)0x8A150008) => (false, "Falha no download: confira a internet e tente de novo."),
        _ => (false, $"Falhou (código 0x{exitCode:X8}). {LastLine(output)}".Trim()),
    };

    /// <summary>Última linha útil da saída do winget (sem as barras de progresso).</summary>
    private static string LastLine(string output) =>
        output.Split('\n', '\r').Select(l => l.Trim())
              .LastOrDefault(l => l.Length > 3 && !l.All(c => "-\\|/█▒ ".Contains(c)) && !l.Contains("KB /") && !l.Contains("MB /")) ?? "";
}
