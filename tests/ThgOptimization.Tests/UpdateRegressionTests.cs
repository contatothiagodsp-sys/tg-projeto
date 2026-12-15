using ThgOptimization;
using ThgOptimization.Core.Diagnostics;
using ThgOptimization.Core.Intelligence;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Aviso de piora depois de atualizar driver ou Windows (voltou na 3.2; os casos são os da 2.4).</summary>
public class UpdateRegressionTests
{
    private static GameSessionRecord Session(int daysAgo, double low1, double avg, string driver, string os = "26300.1") =>
        new(new DateTime(2026, 12, 8).AddDays(-daysAgo), "Cyberpunk 2077", 30, avg, low1, false, Driver: driver, Os: os);

    [Fact]
    public void Warns_once_after_two_sessions_on_the_new_driver()
    {
        var old1 = Session(10, 80, 120, "32.0.15.6000");
        var old2 = Session(8, 82, 121, "32.0.15.6000");
        var new1 = Session(2, 60, 110, "32.0.15.7000");
        var new2 = Session(1, 62, 111, "32.0.15.7000");

        Assert.Null(UpdateRegression.Check(new[] { new1, old2, old1 }, new1));

        var f = UpdateRegression.Check(new[] { new2, new1, old2, old1 }, new2)!;
        Assert.True(f.Worse);
        Assert.Contains("32.0.15.6000 → 32.0.15.7000", f.Text);
        Assert.True(f.Low1Change < -0.2);

        var new3 = Session(0, 61, 110, "32.0.15.7000");
        Assert.Null(UpdateRegression.Check(new[] { new3, new2, new1, old2, old1 }, new3));
    }

    [Fact]
    public void Ignores_noise_and_credits_improvements()
    {
        var old1 = Session(10, 80, 120, "A");
        var old2 = Session(8, 82, 121, "A");
        var noisy = new[] { Session(1, 79, 119, "B"), Session(2, 78, 120, "B"), old2, old1 };
        Assert.Null(UpdateRegression.Check(noisy, noisy[0]));

        var better = new[] { Session(1, 95, 125, "B"), Session(2, 94, 124, "B"), old2, old1 };
        var f = UpdateRegression.Check(better, better[0])!;
        Assert.False(f.Worse);
        Assert.Contains("melhorou", f.Title);
    }

    [Fact]
    public void Names_the_windows_build_when_the_driver_did_not_change()
    {
        var list = new[]
        {
            Session(1, 60, 100, "A", "26300.2"), Session(2, 61, 100, "A", "26300.2"),
            Session(8, 80, 120, "A", "26300.1"), Session(10, 81, 121, "A", "26300.1"),
        };
        var f = UpdateRegression.Check(list, list[0])!;
        Assert.Contains("Windows build 26300.1 → 26300.2", f.Text);
    }

    [Fact]
    public void Sessions_without_fingerprint_never_warn()
    {
        var list = new[]
        {
            new GameSessionRecord(DateTime.Now, "X", 30, 60, 40, false),
            new GameSessionRecord(DateTime.Now.AddDays(-1), "X", 30, 120, 80, false),
        };
        Assert.Null(UpdateRegression.Check(list, list[0]));
    }

    [Fact]
    public void PickPrimaryDriver_escolhe_rx_sobre_radeon_integrada()
    {
        var adapters = new (string Name, string? Version)[]
        {
            ("AMD Radeon(TM) Graphics", "32.0.1000.1"),
            ("AMD Radeon RX 9070 XT", "32.0.2100.5"),
        };
        Assert.Equal("32.0.2100.5", UpdateRegression.PickPrimaryDriver(adapters));

        var reverse = new (string Name, string? Version)[]
        {
            ("AMD Radeon RX 9070 XT", "32.0.2100.5"),
            ("AMD Radeon(TM) Graphics", "32.0.1000.1"),
        };
        Assert.Equal("32.0.2100.5", UpdateRegression.PickPrimaryDriver(reverse));
    }

    [Fact]
    public void PickPrimaryDriver_nvidia_nao_perde_para_intel_arc_integrada_depois()
    {
        var adapters = new (string Name, string? Version)[]
        {
            ("NVIDIA GeForce RTX 4080", "32.0.15.6636"),
            ("Intel(R) Arc(TM) Graphics", "32.0.101.6078"),
        };
        Assert.Equal("32.0.15.6636", UpdateRegression.PickPrimaryDriver(adapters));

        // Arc ainda vence integrada comum; entre dedicadas o desempate é estável e não depende da ordem.
        var arcOverUhd = new (string Name, string? Version)[]
        {
            ("Intel(R) UHD Graphics 770", "31.0.101.5186"),
            ("Intel(R) Arc(TM) A770", "32.0.101.6078"),
        };
        Assert.Equal("32.0.101.6078", UpdateRegression.PickPrimaryDriver(arcOverUhd));

        var twoDedicated = new (string Name, string? Version)[]
        {
            ("NVIDIA GeForce RTX 4080", "32.0.15.6636"),
            ("AMD Radeon RX 9070 XT", "32.0.2100.5"),
        };
        var reverseDedicated = new (string Name, string? Version)[]
        {
            ("AMD Radeon RX 9070 XT", "32.0.2100.5"),
            ("NVIDIA GeForce RTX 4080", "32.0.15.6636"),
        };
        Assert.Equal(
            UpdateRegression.PickPrimaryDriver(twoDedicated),
            UpdateRegression.PickPrimaryDriver(reverseDedicated));
    }

    [Fact]
    public void PickPrimaryDriver_dedicadas_empatadas_nao_dependem_da_ordem_do_wmi()
    {
        var nvidia = (Name: "NVIDIA GeForce RTX 4080", Version: (string?)"32.0.15.6636");
        var amd = (Name: "AMD Radeon RX 9070 XT", Version: (string?)"32.0.2100.5");
        Assert.Equal(
            UpdateRegression.PickPrimaryDriver(new[] { nvidia, amd }),
            UpdateRegression.PickPrimaryDriver(new[] { amd, nvidia }));
    }

    [Fact]
    public void Fingerprint_inclui_identidade_e_mantem_gpu_alvo_ao_permutar_e_trocar_driver()
    {
        var nvidia = new UpdateRegression.AdapterInfo("NVIDIA GeForce RTX 4080", "32.0.15.6636", @"PCI\VEN_10DE&DEV_2704");
        var amd = new UpdateRegression.AdapterInfo("AMD Radeon RX 9070 XT", "32.0.2100.5", @"PCI\VEN_1002&DEV_7550");

        var first = UpdateRegression.PickPrimaryAdapter(new[] { nvidia, amd }, used: @"PCI\VEN_1002&DEV_7550")!;
        var reversed = UpdateRegression.PickPrimaryAdapter(new[] { amd, nvidia }, used: @"PCI\VEN_1002&DEV_7550")!;

        Assert.Equal(first, reversed);
        Assert.False(first.Ambiguous);
        Assert.Equal(@"PCI\VEN_1002&DEV_7550", first.Identity);
        Assert.Equal("32.0.2100.5", first.Version);
        Assert.Contains("32.0.2100.5", first.Fingerprint);
        Assert.Contains(@"PCI\VEN_1002&DEV_7550", first.Fingerprint);
        Assert.True(UpdateRegression.SameDriver(first.Fingerprint, reversed.Fingerprint));

        var otherChanged = UpdateRegression.PickPrimaryAdapter(
            new[] { nvidia with { Version = "32.0.16.0000" }, amd }, used: @"PCI\VEN_1002&DEV_7550")!;
        Assert.Equal(first.Fingerprint, otherChanged.Fingerprint);

        var usedChanged = UpdateRegression.PickPrimaryAdapter(
            new[] { nvidia, amd with { Version = "32.0.2200.9" } }, used: @"PCI\VEN_1002&DEV_7550")!;
        Assert.NotEqual(first.Fingerprint, usedChanged.Fingerprint);
        Assert.False(UpdateRegression.SameDriver(first.Fingerprint, usedChanged.Fingerprint));
    }

    [Fact]
    public void Empate_sem_gpu_usada_indica_ambiguidade_e_prefere_adaptador_ativo()
    {
        var a = new UpdateRegression.AdapterInfo("NVIDIA GeForce RTX 4080", "32.0.15.6636", "pci:0");
        var b = new UpdateRegression.AdapterInfo("AMD Radeon RX 9070 XT", "32.0.2100.5", "pci:1");

        var p1 = UpdateRegression.PickPrimaryAdapter(new[] { a, b })!;
        var p2 = UpdateRegression.PickPrimaryAdapter(new[] { b, a })!;
        Assert.Equal(p1.Fingerprint, p2.Fingerprint);
        Assert.True(p1.Ambiguous);

        var activeB = b with { Active = true };
        var preferred = UpdateRegression.PickPrimaryAdapter(new[] { a, activeB })!;
        var preferredReverse = UpdateRegression.PickPrimaryAdapter(new[] { activeB, a })!;
        Assert.Equal("PCI:1", preferred.Identity);
        Assert.Equal(preferred.Fingerprint, preferredReverse.Fingerprint);
        Assert.False(preferred.Ambiguous);
    }

    [Fact]
    public void Historico_antigo_sem_identidade_continua_interpretado()
    {
        var old1 = Session(10, 80, 120, "32.0.15.6000");
        var old2 = Session(8, 82, 121, "32.0.15.6000");
        const string sameFingerprint = @"32.0.15.6000@PCI\VEN_10DE&DEV_2704";
        var same1 = Session(2, 60, 110, sameFingerprint);
        var same2 = Session(1, 62, 111, sameFingerprint);

        Assert.True(UpdateRegression.SameDriver("32.0.15.6000", sameFingerprint));
        Assert.False(UpdateRegression.SameDriver("32.0.15.6000@pci:0", "32.0.15.6000@pci:1"));
        Assert.Null(UpdateRegression.Check(new[] { same2, same1, old2, old1 }, same2));

        const string newFingerprint = @"32.0.15.7000@PCI\VEN_10DE&DEV_2704";
        var new1 = Session(2, 60, 110, newFingerprint);
        var new2 = Session(1, 62, 111, newFingerprint);
        var finding = UpdateRegression.Check(new[] { new2, new1, old2, old1 }, new2)!;
        Assert.True(finding.Worse);
        Assert.Contains("32.0.15.6000 → 32.0.15.7000", finding.Text);
    }

    [Fact]
    public void Baseline_e_historico_antigos_sem_identidade_nao_viram_troca_de_driver()
    {
        const string oldPlain = "32.0.15.6000";
        const string sameComposite = @"32.0.15.6000@PCI\VEN_10DE&DEV_2704";
        const string newComposite = @"32.0.15.7000@PCI\VEN_10DE&DEV_2704";
        Assert.False(DriverCheck.Changed(oldPlain, sameComposite));
        Assert.True(DriverCheck.Changed(oldPlain, newComposite));
        var sessions = new[] { Session(1, 60, 110, sameComposite), Session(3, 80, 120, oldPlain) };
        Assert.Empty(DriverCheck.KnownChanges(sessions, Array.Empty<ActionRecord>()));
    }

    [Fact]
    public void Cache_do_fingerprint_invalida_depois_de_atualizacao_confirmada()
    {
        var oldSource = UpdateRegression.AdapterSource;
        var oldClock = UpdateRegression.Clock;
        var now = new DateTime(2026, 12, 14, 12, 0, 0);
        var adapter = new UpdateRegression.AdapterInfo("NVIDIA GeForce RTX 4080", "32.0.15.6636", "pci:0", Active: true);
        IReadOnlyList<UpdateRegression.AdapterInfo> current = new[] { adapter };
        UpdateRegression.AdapterSource = () => current;
        UpdateRegression.Clock = () => now;
        UpdateRegression.InvalidateDriverCache();
        try
        {
            string? before = UpdateRegression.CurrentDriverFingerprint();
            Assert.Equal("32.0.15.6636@PCI:0", before);

            current = new[] { adapter with { Version = "32.0.15.7000" } };
            Assert.Equal(before, UpdateRegression.CurrentDriverFingerprint());

            UpdateRegression.InvalidateDriverCache();
            Assert.Equal("32.0.15.7000@PCI:0", UpdateRegression.CurrentDriverFingerprint());

            current = new[] { adapter with { Version = "32.0.15.6636" } };
            UpdateRegression.InvalidateDriverCache();
            Assert.Equal("32.0.15.6636@PCI:0", UpdateRegression.CurrentDriverFingerprint());
            current = new[] { adapter with { Version = "32.0.15.7000" } };
            var old1 = Session(10, 80, 120, "32.0.15.6636@PCI:0");
            var old2 = Session(8, 82, 121, "32.0.15.6636@PCI:0");
            var new1 = Session(2, 60, 110, "32.0.15.7000@PCI:0");
            var new2 = Session(1, 62, 111, "32.0.15.7000@PCI:0");
            Assert.NotNull(UpdateRegression.Check(new[] { new2, new1, old2, old1 }, new2));
            Assert.Equal("32.0.15.7000@PCI:0", UpdateRegression.CurrentDriverFingerprint());
        }
        finally
        {
            UpdateRegression.AdapterSource = oldSource;
            UpdateRegression.Clock = oldClock;
            UpdateRegression.InvalidateDriverCache();
        }
    }

    [Fact]
    public void PickPrimaryDriver_ignora_microsoft_basic_versao_vazia_e_lista_vazia()
    {
        var onlyBasic = new (string Name, string? Version)[]
        {
            ("Microsoft Basic Display Adapter", "10.0.26100.1"),
            ("NVIDIA GeForce RTX 4080", "   "),
            ("AMD Radeon RX 9070 XT", null),
        };
        Assert.Null(UpdateRegression.PickPrimaryDriver(onlyBasic));
        Assert.Null(UpdateRegression.PickPrimaryDriver(Array.Empty<(string Name, string? Version)>()));
    }
}
