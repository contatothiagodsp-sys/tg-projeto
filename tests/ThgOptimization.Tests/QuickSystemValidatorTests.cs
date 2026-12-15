using ThgOptimization.Core.Benchmark;

namespace ThgOptimization.Tests;

public class QuickSystemValidatorTests
{
    private static readonly DateTime T = new(2026, 12, 14, 10, 0, 0);

    private static QuickValidationSnapshot Snap(int tweaksActive, int tweaksTotal, int turboScore, double cpu = 1000) =>
        new(T, "x", false, cpu, 50, 60, 70, 8000, 0.5, tweaksActive, tweaksTotal, turboScore);

    [Fact]
    public void Contagem_de_ajustes_maior_nao_vira_ganho_de_desempenho()
    {
        var before = Snap(0, 10, 0);
        var after = Snap(5, 10, 0);

        var cmp = QuickSystemValidator.Compare(before, after);

        Assert.DoesNotContain("Ganho", cmp.Headline);
        Assert.DoesNotContain("Melhora", cmp.Headline);
        Assert.DoesNotContain("pioraram", cmp.Headline);
        var tweaks = cmp.Rows.Single(r => r.Metric == "Ajustes Windows");
        Assert.Equal(0, tweaks.Goodness);
        Assert.Equal(QuickValidationMetricKind.Inventory, tweaks.Kind);
    }

    [Fact]
    public void Estado_nao_coletado_fica_ausente()
    {
        var before = new QuickValidationSnapshot(T, "Antes", false, 1000, 50, 60, 70, 8000, 0.5, null, null, null);
        var after = new QuickValidationSnapshot(T.AddSeconds(10), "Depois", false, 1000, 50, 60, 70, 8000, 0.5, null, null, null);

        var cmp = QuickSystemValidator.Compare(before, after);

        var tweaks = cmp.Rows.Single(r => r.Metric == "Ajustes Windows");
        Assert.Equal("—", tweaks.Before);
        Assert.Equal("—", tweaks.After);
        Assert.Equal("—", tweaks.DeltaText);
        Assert.Equal(0, tweaks.Goodness);
        Assert.DoesNotContain(cmp.Rows, r => r.Metric == "Nota TURBO" && (r.Before != "—" || r.After != "—"));
        Assert.DoesNotContain("Ganho", cmp.Headline);
    }

    [Fact]
    public void Nota_de_configuracao_nao_conta_como_desempenho()
    {
        var before = Snap(3, 15, 72);
        var after = Snap(3, 15, 92);

        var cmp = QuickSystemValidator.Compare(before, after);

        var note = cmp.Rows.Single(r => r.Metric == "Nota TURBO");
        Assert.Equal(QuickValidationMetricKind.Configuration, note.Kind);
        Assert.DoesNotContain("Ganho", cmp.Headline);
        Assert.DoesNotContain("Melhora", cmp.Headline);
    }
}
