using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Performance;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

public class Release230Tests
{
    private static CpuTopologySnapshot MakeTopology(int logicalCount, bool asymmetricL3)
    {
        var cpus = new List<LogicalCpu>(logicalCount);
        for (int i = 0; i < logicalCount; i++)
        {
            int ccd = asymmetricL3 && i >= logicalCount / 2 ? 1 : 0;
            cpus.Add(new LogicalCpu((uint)(i + 1), 0, (byte)i, i / 2, ccd, 0));
        }
        var caches = asymmetricL3
            ? new List<CacheDomain> { new(0, 96UL << 20), new(1, 32UL << 20) }
            : new List<CacheDomain> { new(0, 32UL << 20) };
        return new CpuTopologySnapshot(cpus, caches, "AuthenticAMD");
    }

    [Fact]
    public void GamerBoostOrchestrator_ApplyGameModeDefaults_enables_safe_items_and_preserves_optional_flags()
    {
        var settings = new AppSettings
        {
            AutoGameMode = false,
            GameModeCleanRam = false,
            GameModePowerPlan = false,
            GameModeQuiet = false,
            GameModeMaxRefresh = false,
            GameModeProBalance = false,
            GameModeEcoQos = false,
            GameModeServices = false,
            GameModeCloseApps = true,
            GameModeSuspend = true,
            GameModeTimer = true,
            GameModeAvoidCpu0 = true,
        };

        GamerBoostOrchestrator.ApplyGameModeDefaults(settings, MakeTopology(16, asymmetricL3: false), hasGameCoresMask: true);

        Assert.True(settings.AutoGameMode);
        Assert.True(settings.GameModeCleanRam);
        Assert.True(settings.GameModePowerPlan);
        Assert.True(settings.GameModeQuiet);
        Assert.True(settings.GameModeMaxRefresh);
        Assert.True(settings.GameModeProBalance);
        Assert.True(settings.GameModeEcoQos);
        Assert.True(settings.GameModeServices);
        Assert.True(settings.GameModeBgCores);
        Assert.True(settings.GameModeAffinity);

        // Opcionais do usuário nunca são sobrescritos pelo 1-clique
        Assert.True(settings.GameModeCloseApps);
        Assert.True(settings.GameModeSuspend);
        Assert.True(settings.GameModeTimer);
        Assert.True(settings.GameModeAvoidCpu0);
    }

    [Fact]
    public void GamerBoostOrchestrator_ApplyGameModeDefaults_disables_bg_cores_on_dual_ccd_x3d()
    {
        var settings = new AppSettings { GameModeBgCores = true };
        GamerBoostOrchestrator.ApplyGameModeDefaults(settings, MakeTopology(16, asymmetricL3: true), hasGameCoresMask: true);
        Assert.False(settings.GameModeBgCores);
    }

    [Fact]
    public void GamerBoostOrchestrator_SelectRecommendedWindowsTweaks_respects_weight_safety_cpu_and_laptop()
    {
        var tweaks = new List<Tweak>
        {
            new() { Id = "safe_desk", Weight = 4, Safety = TweakSafety.Safe },
            new() { Id = "laptop_skip", Weight = 3, Safety = TweakSafety.Safe, LaptopCaution = true },
            new() { Id = "zero_weight", Weight = 0, Safety = TweakSafety.Safe },
            new() { Id = "moderate", Weight = 5, Safety = TweakSafety.Moderate },
            new() { Id = "x3d_avoid", Weight = 6, Safety = TweakSafety.Safe, AvoidFor = c => c.Contains("7950X3D") ? "X3D" : null },
        };

        var desktop = GamerBoostOrchestrator.SelectRecommendedWindowsTweaks(tweaks, "AMD Ryzen 7 9800X3D", isLaptop: false);
        Assert.Equal(new[] { "safe_desk", "laptop_skip", "x3d_avoid" }, desktop.Select(t => t.Id));

        var laptop = GamerBoostOrchestrator.SelectRecommendedWindowsTweaks(tweaks, "AMD Ryzen 7 9800X3D", isLaptop: true);
        Assert.Equal(new[] { "safe_desk", "x3d_avoid" }, laptop.Select(t => t.Id));

        var x3dDual = GamerBoostOrchestrator.SelectRecommendedWindowsTweaks(tweaks, "AMD Ryzen 9 7950X3D", isLaptop: false);
        Assert.Equal(new[] { "safe_desk", "laptop_skip" }, x3dDual.Select(t => t.Id));
    }

    [Fact]
    public void QuickSystemValidator_Compare_detects_real_improvements_and_ignores_noise()
    {
        var now = new DateTime(2026, 12, 7, 17, 0, 0);
        var before = new QuickValidationSnapshot(now, "Antes", false, 1000, 1800, 40.0, 80.0, 4000, 15.62, 3, 15, 72);
        var after = new QuickValidationSnapshot(now.AddSeconds(15), "Depois", true, 1120, 1100, 44.0, 72.0, 5200, 1.00, 11, 15, 92);

        var cmp = QuickSystemValidator.Compare(before, after);
        Assert.All(cmp.Rows.Where(r => r.Kind == QuickValidationMetricKind.Physical), r => Assert.True(r.Goodness > 0, $"Esperado ganho positivo para {r.Metric}"));
        var inventory = cmp.Rows.Single(r => r.Kind == QuickValidationMetricKind.Inventory);
        Assert.Equal(0, inventory.Goodness);
        Assert.Contains("Ganho real detectado", cmp.Headline);

        var noisyAfter = new QuickValidationSnapshot(now.AddSeconds(15), "Depois", true, 1005, 1785, 40.2, 79.5, 4020, 15.60, 3, 15, 72);
        var noisyCmp = QuickSystemValidator.Compare(before, noisyAfter);
        Assert.All(noisyCmp.Rows, r => Assert.Equal(0, r.Goodness));
    }

    [Fact]
    public void WhatsNew_has_230_notes()
    {
        Assert.True(WhatsNew.ShouldShow("2.2.0", "2.3.0"));
        Assert.False(WhatsNew.ShouldShow("2.3.0", "2.3.0"));
        Assert.False(string.IsNullOrWhiteSpace(WhatsNew.NotesFor("2.3.0")));
    }
}
