using System.IO;
using System.Runtime.CompilerServices;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

internal sealed record RealFolderSnapshot(bool Exists, DateTime CreationUtc, DateTime LastWriteUtc, Dictionary<string, (long Length, DateTime LastWriteUtc)> Entries)
{
    internal static RealFolderSnapshot Capture(string folder)
    {
        if (!Directory.Exists(folder))
            return new RealFolderSnapshot(false, default, default, new(StringComparer.OrdinalIgnoreCase));

        var dirInfo = new DirectoryInfo(folder);
        var entries = new Dictionary<string, (long Length, DateTime LastWriteUtc)>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(folder, path);
            if (Directory.Exists(path))
            {
                entries[rel + Path.DirectorySeparatorChar] = (0, Directory.GetLastWriteTimeUtc(path));
            }
            else
            {
                var fi = new FileInfo(path);
                entries[rel] = (fi.Length, fi.LastWriteTimeUtc);
            }
        }
        return new RealFolderSnapshot(true, dirInfo.CreationTimeUtc, dirInfo.LastWriteTimeUtc, entries);
    }

    internal static string? Diff(RealFolderSnapshot before, RealFolderSnapshot after, string folder)
    {
        if (!before.Exists && after.Exists)
            return $"A pasta real de configurações foi criada durante os testes: {folder}";
        if (before.Exists && !after.Exists)
            return $"A pasta real de configurações foi removida durante os testes: {folder}";
        if (!before.Exists && !after.Exists)
            return null;

        foreach (var (rel, prev) in before.Entries)
        {
            if (!after.Entries.TryGetValue(rel, out var cur))
                return $"Entrada removida da pasta real ({folder}): {rel}";
            if (prev != cur)
                return $"Entrada alterada na pasta real ({folder}): {rel} ({prev.Length}B/{prev.LastWriteUtc:O} -> {cur.Length}B/{cur.LastWriteUtc:O})";
        }
        foreach (string rel in after.Entries.Keys)
        {
            if (!before.Entries.ContainsKey(rel))
                return $"Entrada criada na pasta real ({folder}): {rel}";
        }
        if (before.LastWriteUtc != after.LastWriteUtc)
            return $"A pasta real de configurações ({folder}) teve modificação: {before.LastWriteUtc:O} -> {after.LastWriteUtc:O}";
        return null;
    }
}

internal static class TestSetup
{
    internal static readonly string Folder = Path.Combine(Path.GetTempPath(), $"thg-testes-{Environment.ProcessId}");
    internal static string RealSettingsFolder { get; private set; } = "";
    internal static RealFolderSnapshot RealSettingsBaseline { get; private set; } = null!;

    /// <summary>
    /// Isola a suíte do Core como TestIsolation faz na UI: pasta temporária por processo, log à parte, cofre de teste e
    /// agente padrão desligado. Captura antes o retrato da pasta real para o teste-guarda detectar qualquer toque nela.
    /// </summary>
    [ModuleInitializer]
    internal static void Isolate()
    {
        RealSettingsFolder = SecureFolder.UserPathOnly();
        RealSettingsBaseline = RealFolderSnapshot.Capture(RealSettingsFolder);

        Directory.CreateDirectory(Folder);
        AppLog.RedirectAll(Path.Combine(Folder, "thg.log"));
        AppSettings.UseFolderForTests(Folder);
        CryptoVault.UseDefaultForTests(CryptoVault.ForDirectory(Folder, "S-1-5-21-CORETESTS"));
        AgentIpc.OfflineForTests = true;
        WindowsTweaks.PciWmiQuery = static (_, _, _) => new List<string>();
    }

    [ModuleInitializer]
    internal static void RaiseThreadPoolFloor()
    {
        ThreadPool.GetMinThreads(out int workers, out int io);
        ThreadPool.SetMinThreads(Math.Max(workers, 64), Math.Max(io, 64));
    }
}

internal static class RepoText
{
    internal static readonly string Root = FindRoot();
    internal static readonly string CoreRoot = Path.Combine(Root, "src", "ThgOptimization.Core");
    internal static readonly string AvaloniaRoot = Path.Combine(Root, "src", "ThgOptimization.Avalonia");

    private static string FindRoot()
    {
        string? d = AppContext.BaseDirectory;
        while (d != null && !System.IO.File.Exists(Path.Combine(d, "tHgOptimization.sln")))
            d = Directory.GetParent(d)?.FullName;
        return d ?? Directory.GetCurrentDirectory();
    }

    internal static string File(string relativeOrName)
    {
        foreach (string baseDir in new[] { CoreRoot, AvaloniaRoot, Root })
        {
            string p = Path.Combine(baseDir, relativeOrName);
            if (System.IO.File.Exists(p)) return System.IO.File.ReadAllText(p);
        }
        throw new FileNotFoundException($"Arquivo não encontrado no repositório: {relativeOrName}");
    }
}
