using System.Text.RegularExpressions;
using ThgOptimization.Infrastructure;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>
/// Declarações nativas geradas pelo CsWin32 (NativeMethods.txt) no lugar das escritas à mão. As chamadas aqui só leem
/// o plano de energia, então rodam em qualquer Windows, inclusive no CI.
/// </summary>
public class NativeInteropTests
{
    /// <summary>[DllImport]/[LibraryImport] escritos à mão hoje. Ao migrar mais funções para o CsWin32, baixe este número.</summary>
    private const int ManualImportCeiling = 216;

    [Fact]
    public void Declaracoes_manuais_so_diminuem()
    {
        int count = Directory.EnumerateFiles(Path.Combine(RepoText.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Sum(p => Regex.Matches(File.ReadAllText(p), @"\b(DllImport|LibraryImport)\(\s*(""|[A-Z][A-Za-z]*\b)").Count);
        Assert.True(count <= ManualImportCeiling,
            $"{count} declarações nativas à mão (teto {ManualImportCeiling}). Declare pelo NativeMethods.txt (CsWin32) em vez de [DllImport].");
    }

    [Fact]
    public void Plano_ativo_aparece_na_lista_com_nome()
    {
        string? active = PowerApi.ActiveScheme();
        Assert.NotNull(active);
        Assert.True(Guid.TryParse(active, out _));
        var schemes = PowerApi.Schemes();
        Assert.NotNull(schemes);
        Assert.Contains(schemes!, s => string.Equals(s.Guid, active, StringComparison.OrdinalIgnoreCase));
        // Nome de fábrica vem como recurso ("@...powrprof.dll,-14") e precisa sair traduzido, nunca com o "@".
        Assert.All(schemes!, s => Assert.False(s.Name.StartsWith('@'), s.Name));
        Assert.Contains(schemes!, s => s.Name.Length > 0);
    }

    [Fact]
    public void Le_o_estado_minimo_do_processador_do_plano_ativo()
    {
        const string processor = "54533251-82be-4824-96c1-47b60b740d00", minState = "893dee8e-2bef-41e0-89c6-b55d0929964c";
        int? ac = PowerApi.ReadAc(null, processor, minState);
        Assert.NotNull(ac);
        Assert.InRange(ac!.Value, 0, 100);
        Assert.Null(PowerApi.ReadAc("não é guid", processor, minState));
    }

    [Fact]
    public void Modern_standby_responde()
    {
        Assert.NotNull(PowerApi.IsModernStandby());
    }
}
