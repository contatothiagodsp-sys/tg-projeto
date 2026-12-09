using System.IO;
using System.Runtime.CompilerServices;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Avalonia.Tests;

/// <summary>
/// Os testes de UI fecham a janela principal com ExitApp, que grava as configurações e fala com o agente. Nada disso pode
/// chegar ao PC de quem roda os testes: pasta de configurações e cofre temporários, log à parte e agente desligado.
/// </summary>
internal static class TestIsolation
{
    internal static readonly string Folder = Path.Combine(Path.GetTempPath(), $"thg-ui-testes-{Environment.ProcessId}");

    [ModuleInitializer]
    internal static void Isolate()
    {
        Directory.CreateDirectory(Folder);
        AppLog.RedirectAll(Path.Combine(Folder, "thg.log"));
        AppSettings.UseFolderForTests(Folder);
        CryptoVault.UseDefaultForTests(CryptoVault.ForDirectory(Folder, "S-1-5-21-UITESTS"));
        AgentIpc.OfflineForTests = true;
    }

    /// <summary>A versão do produto, lida do Directory.Build.props (a fonte única), para nenhum teste fixar um número.</summary>
    internal static Version ProjectVersion()
    {
        string? d = AppContext.BaseDirectory;
        while (d != null && !File.Exists(Path.Combine(d, "Directory.Build.props"))) d = Directory.GetParent(d)?.FullName;
        if (d == null) throw new FileNotFoundException("Directory.Build.props não encontrado acima da pasta dos testes.");
        var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Path.Combine(d, "Directory.Build.props")), @"<Version>([\d.]+)</Version>");
        return Version.Parse(m.Groups[1].Value);
    }
}
