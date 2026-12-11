using System.IO;
using System.Text.RegularExpressions;
using ThgOptimization.Infrastructure;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>
/// Garante que o acesso WMI fique concentrado em <see cref="Wmi"/> e que falhas de consulta nunca derrubem o app.
/// </summary>
public class WmiUsageTests
{
    private static readonly Regex WmiInstantiation = new(
        @"\bnew\s+(?:System\.Management\.)?(?:ManagementObjectSearcher|ManagementScope|ManagementClass|ManagementObject)\b",
        RegexOptions.Compiled);

    [Fact]
    public void Wmi_so_pode_ser_instanciado_em_Infrastructure_Wmi()
    {
        string srcRoot = Path.Combine(RepoText.Root, "src");
        string wmiPath = Path.GetFullPath(Path.Combine(srcRoot, "ThgOptimization.Core", "Infrastructure", "Wmi.cs"));
        int outside = 0;
        int inside = 0;
        var offenders = new List<string>();

        foreach (string file in Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;

            int count = WmiInstantiation.Matches(File.ReadAllText(file)).Count;
            if (string.Equals(Path.GetFullPath(file), wmiPath, StringComparison.OrdinalIgnoreCase))
            {
                inside += count;
            }
            else if (count > 0)
            {
                outside += count;
                offenders.Add($"{Path.GetRelativePath(RepoText.Root, file)} ({count})");
            }
        }

        Assert.True(inside > 0, "Wmi.cs precisa conter as instanciações centralizadas do WMI.");
        Assert.True(outside == 0, $"Instanciação direta de WMI fora de Infrastructure/Wmi.cs: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Consulta_invalida_devolve_lista_vazia_sem_excecao()
    {
        var list = Wmi.Query("teste", "SELECT * FROM ClasseInexistenteThgOptimization", r => r.Str("Name"));
        Assert.NotNull(list);
        Assert.Empty(list);
    }

    [Fact]
    public void Win32_OperatingSystem_devolve_um_item()
    {
        var list = Wmi.Query("teste", "SELECT Caption FROM Win32_OperatingSystem", r => r.Str("Caption"));
        Assert.Single(list);
        Assert.False(string.IsNullOrWhiteSpace(list[0]));
    }
}
