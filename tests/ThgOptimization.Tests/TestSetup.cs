using System.IO;
using System.Runtime.CompilerServices;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

internal static class TestSetup
{
    /// <summary>Os testes exercitam caminhos que registram erros: nada disso pode cair no thg.log real de quem roda os testes.</summary>
    [ModuleInitializer]
    internal static void RedirectLog() =>
        AppLog.RedirectAll(Path.Combine(Path.GetTempPath(), $"thg-testes-{Environment.ProcessId}.log"));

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
