using System.IO;

namespace ThgOptimization.Core.Diagnostics;

/// <summary>
/// Linha de comando do autoteste (tHgOptimization.exe --autoteste &lt;arquivo.json&gt;): roda o modo leitura sem abrir
/// janela, grava o JSON no caminho indicado, imprime o resumo em texto e sai com 0 (sem falhas) ou 1 (alguma falha).
/// </summary>
public static class SelfTestCommand
{
    public const string Flag = "--autoteste";
    public const int ExitOk = 0;
    public const int ExitFailed = 1;

    public static bool Matches(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return IndexOfFlag(args) >= 0;
    }

    public static bool TryGetOutputPath(IReadOnlyList<string> args, out string? outputPath)
    {
        ArgumentNullException.ThrowIfNull(args);
        outputPath = null;
        int at = IndexOfFlag(args);
        if (at < 0 || at + 1 >= args.Count) return false;
        string value = args[at + 1];
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)) return false;
        outputPath = value;
        return true;
    }

    public static int Run(
        IReadOnlyList<string> args,
        Func<ISelfTestProvider> providerFactory,
        TextWriter output,
        TextWriter? error = null,
        SelfTestOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(providerFactory);
        ArgumentNullException.ThrowIfNull(output);
        error ??= output;

        if (!TryGetOutputPath(args, out string? outputPath) || outputPath is null)
        {
            error.WriteLine("Uso: tHgOptimization.exe --autoteste <arquivo.json>");
            return ExitFailed;
        }

        SelfTestReport report;
        try
        {
            ISelfTestProvider provider = providerFactory();
            report = SelfTest.RunRead(provider, options);
        }
        catch (Exception)
        {
            error.WriteLine("O autoteste não pôde ser executado.");
            return ExitFailed;
        }

        try
        {
            report.SaveJson(outputPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error.WriteLine("Não foi possível gravar o arquivo do autoteste.");
            return ExitFailed;
        }

        output.WriteLine(report.ToText());
        return report.Passed ? ExitOk : ExitFailed;
    }

    private static int IndexOfFlag(IReadOnlyList<string> args)
    {
        for (int i = 0; i < args.Count; i++)
            if (string.Equals(args[i], Flag, StringComparison.Ordinal)) return i;
        return -1;
    }
}
