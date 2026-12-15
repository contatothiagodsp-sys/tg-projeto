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
    internal static string RealSettingsFolder { get; private set; } = "";
    internal static bool RealFolderExistedAtStart { get; private set; }
    internal static DateTime RealFolderLastWriteAtStart { get; private set; }
    internal static Dictionary<string, (long Length, DateTime LastWriteUtc)> RealEntriesAtStart { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    internal static Dictionary<string, (long Length, DateTime LastWriteUtc)> SnapshotEntries(string folder, out bool exists, out DateTime dirWrite)
    {
        var map = new Dictionary<string, (long Length, DateTime LastWriteUtc)>(StringComparer.OrdinalIgnoreCase);
        exists = Directory.Exists(folder);
        dirWrite = exists ? Directory.GetLastWriteTimeUtc(folder) : default;
        if (!exists) return map;
        foreach (string path in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(folder, path);
            map[Directory.Exists(path) ? rel + Path.DirectorySeparatorChar : rel] = Directory.Exists(path)
                ? (0, Directory.GetLastWriteTimeUtc(path))
                : (new FileInfo(path).Length, File.GetLastWriteTimeUtc(path));
        }
        return map;
    }

    [ModuleInitializer]
    internal static void Isolate()
    {
        RealSettingsFolder = SecureFolder.UserPathOnly();
        RealEntriesAtStart = SnapshotEntries(RealSettingsFolder, out bool existed, out DateTime dirWrite);
        RealFolderExistedAtStart = existed;
        RealFolderLastWriteAtStart = dirWrite;

        Directory.CreateDirectory(Folder);
        AppLog.RedirectAll(Path.Combine(Folder, "thg.log"));
        AppSettings.UseFolderForTests(Folder);
        CryptoVault.UseDefaultForTests(CryptoVault.ForDirectory(Folder, "S-1-5-21-UITESTS"));
        AgentIpc.OfflineForTests = true;
        WindowsTweaks.PciWmiQuery = static (_, _, _) => new List<string>();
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
