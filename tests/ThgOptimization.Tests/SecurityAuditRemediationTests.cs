using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

public sealed class SecurityAuditRemediationTests
{
    [Theory]
    [InlineData("tHgOptimization.Agent.v2", true)]
    [InlineData("thg-test_123", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("../evil", false)]
    [InlineData(@"foo\bar", false)]
    [InlineData("pipe name", false)]
    [InlineData("pipe\" --inject", false)]
    public void AgentIpc_valida_nomes_de_pipe(string? name, bool expected)
    {
        Assert.Equal(expected, AgentIpc.IsValidPipeName(name));
    }

    [Fact]
    public void AgentIpc_usuario_nao_recebe_FullControl_no_pipe()
    {
        var sec = AgentIpc.BuildPipeSecurity();
        var userSid = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(userSid);
        var rules = sec.GetAccessRules(true, false, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .Where(r => r.IdentityReference.Equals(userSid) && r.AccessControlType == AccessControlType.Allow)
            .ToList();
        Assert.NotEmpty(rules);
        Assert.All(rules, r =>
        {
            Assert.Equal(PipeAccessRights.ReadWrite, r.PipeAccessRights & ~PipeAccessRights.Synchronize);
            Assert.False(r.PipeAccessRights.HasFlag(PipeAccessRights.ChangePermissions));
            Assert.False(r.PipeAccessRights.HasFlag(PipeAccessRights.CreateNewInstance));
        });
    }

    [Theory]
    [InlineData("7zip.7zip", true)]
    [InlineData("VideoLAN.VLC", true)]
    [InlineData("7zip.7zip && calc.exe", false)]
    [InlineData("7zip.7zip --override", false)]
    [InlineData("../evil", false)]
    [InlineData("", false)]
    public void AppInstaller_rejeita_WingetId_invalido(string id, bool expected)
    {
        Assert.Equal(expected, AppInstaller.IsValidWingetId(id));
    }

    [Fact]
    public void SilentDriverInstaller_recusa_fabricante_desconhecido_fail_closed()
    {
        Assert.False(SilentDriverInstaller.IsPublisherOf("CN=Microsoft Corporation", "VendorDesconhecido"));
        Assert.False(SilentDriverInstaller.IsPublisherOf("CN=NVIDIA Corporation", "VendorDesconhecido"));
        Assert.True(SilentDriverInstaller.IsPublisherOf("CN=NVIDIA Corporation", "NVIDIA"));
        Assert.True(SilentDriverInstaller.IsPublisherOf("CN=Intel Corporation", "Intel"));
        Assert.True(SilentDriverInstaller.IsPublisherOf("CN=Advanced Micro Devices, Inc.", "AMD"));
        Assert.True(SilentDriverInstaller.IsPublisherOf("CN=Realtek Semiconductor Corp.", "Realtek"));
    }

    [Fact]
    public void SecurityAudit_classifica_modos_wifi_inseguros_corretamente()
    {
        Assert.Equal((CheckLevel.Bad, "Aberta (sem senha)"),
            (SecurityAudit.ClassifyWifi(false, 1, 0).Level, SecurityAudit.ClassifyWifi(false, 1, 0).Label));
        Assert.Equal((CheckLevel.Bad, "WEP"),
            (SecurityAudit.ClassifyWifi(true, 2, 1).Level, SecurityAudit.ClassifyWifi(true, 2, 1).Label));
        Assert.Equal((CheckLevel.Bad, "WEP"),
            (SecurityAudit.ClassifyWifi(true, 1, 0x101).Level, SecurityAudit.ClassifyWifi(true, 1, 0x101).Label));
        Assert.Equal((CheckLevel.Warn, "WPA/TKIP"),
            (SecurityAudit.ClassifyWifi(true, 4, 2).Level, SecurityAudit.ClassifyWifi(true, 4, 2).Label));
        Assert.Equal((CheckLevel.Warn, "OWE (aberta criptografada)"),
            (SecurityAudit.ClassifyWifi(true, 10, 4).Level, SecurityAudit.ClassifyWifi(true, 10, 4).Label));
        Assert.Equal((CheckLevel.Ok, "WPA3"),
            (SecurityAudit.ClassifyWifi(true, 8, 4).Level, SecurityAudit.ClassifyWifi(true, 8, 4).Label));
        Assert.Equal((CheckLevel.Ok, "WPA2"),
            (SecurityAudit.ClassifyWifi(true, 7, 4).Level, SecurityAudit.ClassifyWifi(true, 7, 4).Label));
    }

    [Fact]
    public void Vdf_rejeita_aninhamento_excessivo()
    {
        string deep = string.Concat(Enumerable.Repeat("\"k\" { ", 80)) + string.Concat(Enumerable.Repeat("}", 80));
        Assert.Throws<InvalidDataException>(() => Vdf.Parse(deep));
    }

    [Theory]
    [InlineData("http://localhost:54235/razer/chromasdk/session-1", true)]
    [InlineData("http://127.0.0.1:54235/razer/chromasdk/session-1", true)]
    [InlineData("http://169.254.169.254/latest/meta-data", false)]
    [InlineData("https://evil.example.com/hook", false)]
    [InlineData("http://user:pass@localhost:54235/session", false)]
    [InlineData("file:///C:/Windows/win.ini", false)]
    public void RazerChroma_aceita_apenas_uri_loopback_valida(string uri, bool expected)
    {
        bool ok = RazerChromaBackend.IsValidSessionUri(uri, out _);
        Assert.Equal(expected, ok);
    }

    [Fact]
    public void DiagnosticBundle_remove_sid_e_neutraliza_csv_injection_com_espaco_ou_tab()
    {
        string redacted = DiagnosticBundle.Redact(@"Usuario S-1-5-21-123456789-987654321-111222333-1001 logou", @"C:\Users\Teste", "Teste", "PCGAMER");
        Assert.DoesNotContain("S-1-5-21-", redacted);
        Assert.Contains("<sid>", redacted);

        string row = DiagnosticBundle.Csv(" =cmd|' /C calc'!A0", "\t+1+1", "ok");
        Assert.StartsWith("' =cmd", row);
        Assert.Contains("'\t+1+1", row);
    }

    [Fact]
    public void CrashReporter_neutraliza_quebra_de_bloco_markdown()
    {
        var report = CrashReporter.Prepare("owner/repo", "3.0.0", "erro ```\ninjetado");
        Assert.Contains("erro '''", report.Text);
        Assert.Equal(2, report.Text.Split("```", StringSplitOptions.None).Length - 1);
    }
}
