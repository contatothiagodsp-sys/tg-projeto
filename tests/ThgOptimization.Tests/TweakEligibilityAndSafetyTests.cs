using ThgOptimization.Core.Performance;
using Xunit;

namespace ThgOptimization.Tests;

public class TweakEligibilityAndSafetyTests
{
    private const string DesktopCpu = "AMD Ryzen 7 9800X3D";

    [Fact]
    public void L038_unavailable_tweak_never_becomes_autofix_candidate_in_turbo_or_boost()
    {
        int writes = 0;
        var nullTweak = new Tweak
        {
            Id = "power",
            Title = "Plano de energia",
            Weight = 6,
            Read = () => null,
            Write = (_, _) => writes++,
            Restore = _ => { },
        };
        var throwingTweak = new Tweak
        {
            Id = "usbsuspend",
            Title = "USB",
            Weight = 3,
            Read = () => throw new InvalidOperationException("sem leitura"),
            Write = (_, _) => writes++,
            Restore = _ => { },
        };
        var restartNullTweak = new Tweak
        {
            Id = "timerres",
            Title = "Timer",
            Weight = 2,
            NeedsRestart = true,
            Read = () => null,
            Write = (_, _) => writes++,
            Restore = _ => { },
        };

        // 1. TURBO (GamerAudit)
        var turboNull = GamerAudit.CheckTweak(nullTweak, DesktopCpu, false);
        var turboThrow = GamerAudit.CheckTweak(throwingTweak, DesktopCpu, false);
        Assert.Equal(CheckLevel.Info, turboNull.Level);
        Assert.Equal(FixKind.None, turboNull.Fix);
        Assert.False(turboNull.InTurbo);
        Assert.Null(turboNull.AutoFix);
        Assert.Equal("Indisponível", turboNull.Found);

        Assert.Equal(CheckLevel.Info, turboThrow.Level);
        Assert.Equal(FixKind.None, turboThrow.Fix);
        Assert.False(turboThrow.InTurbo);
        Assert.Null(turboThrow.AutoFix);
        Assert.Equal("Indisponível", turboThrow.Found);

        // 2. GAME BOOST (GameBoostSession)
        var s = new AppSettings();
        var boostRes = GameBoostSession.Apply(s, new[] { nullTweak, throwingTweak, restartNullTweak }, DesktopCpu, isLaptop: false);
        Assert.Equal(0, writes);
        Assert.Equal(0, boostRes.Applied);
        Assert.Equal(0, boostRes.RestartPending);
        Assert.False(GameBoostSession.HasPendingSession(s));
        Assert.Empty(s.BoostSessionTweaks);
    }

    [Fact]
    public void L038_inconclusive_post_write_verification_keeps_pending_copy_in_boost()
    {
        int readStep = 0;
        var tweak = new Tweak
        {
            Id = "gamedvr",
            Title = "Game DVR",
            Weight = 6,
            Read = () =>
            {
                readStep++;
                return readStep == 1 ? false : null; // antes era false; após escrever, leitura falha/fica nula
            },
            Write = (_, st) => st.TweakBackup["gamedvr.a"] = "1",
            Restore = _ => { },
        };

        var s = new AppSettings();
        var res = GameBoostSession.Apply(s, new[] { tweak }, DesktopCpu, isLaptop: false);

        Assert.Equal(0, res.Applied);
        Assert.Equal(1, res.Failed);
        Assert.True(GameBoostSession.HasPendingSession(s));
        Assert.Contains("gamedvr", s.BoostSessionTweaks);
        Assert.Equal("1", s.TweakBackup["gamedvr.a"]);
    }

    [Fact]
    public void L041_and_sec52_policy_weights_cautions_and_conditional_descriptions()
    {
        var defs = WindowsTweaks.Definitions();
        var byId = defs.ToDictionary(t => t.Id, StringComparer.Ordinal);

        var threadDirector = byId["thread.director"];
        Assert.Equal(0, threadDirector.Weight);
        Assert.Equal(TweakImpact.Situational, threadDirector.Impact);
        Assert.Contains("HETEROPOLICY", threadDirector.Description + " " + threadDirector.Effect, StringComparison.OrdinalIgnoreCase);

        // RestoreCatalog preserva thread.director com a identidade original para restaurar backups antigos.
        var catalog = WindowsTweaks.RestoreCatalog(new AppSettings());
        var catalogThreadDirector = Assert.Single(catalog, t => t.Id == "thread.director");
        Assert.True(WindowsTweaks.BackupMatchesTweak("thread.director.381b4222-f694-41f0-9685-ff5bb260df2e", catalogThreadDirector.Id));

        Assert.True(byId["usbsuspend"].LaptopCaution);
        Assert.Equal(0, byId["gpumsi"].Weight);
        Assert.Equal(0, byId["iomsi"].Weight);
        Assert.Equal(0, byId["autohdr"].Weight);
        Assert.Equal(TweakImpact.Situational, byId["autohdr"].Impact);

        // Linguagem condicional em MMCSS, NVMe e timer (sem prometer ganho).
        foreach (var id in new[] { "mmcss", "nvmepm", "nvmeapst", "timerres" })
        {
            string text = $"{byId[id].Description} {byId[id].Effect}";
            Assert.DoesNotContain("Evita engasgos", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Frametime mais estável", text, StringComparison.OrdinalIgnoreCase);
        }

        var compTimer = WindowsTweaks.CompetitiveDefinitions(defs, new AppSettings()).Single(t => t.Id == "comp.timer");
        Assert.DoesNotContain("Melhora a consistência", compTimer.Effect, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task L037_legacy_paths_currently_diverge_on_avoidfor_laptop_and_safety()
    {
        var applied = new List<string>();
        Tweak Make(string id, int weight = 3, TweakSafety safety = TweakSafety.Safe, TweakImpact impact = TweakImpact.Medium,
            bool laptopCaution = false, bool restart = false, Func<string, string?>? avoidFor = null) => new()
        {
            Id = id, Title = id, Weight = weight, Safety = safety, Impact = impact,
            LaptopCaution = laptopCaution, NeedsRestart = restart,
            AvoidFor = avoidFor ?? (_ => null),
            Read = () => false,
            Write = (_, _) => applied.Add(id),
            Restore = _ => { },
        };

        var power = Make("power", weight: 6, laptopCaution: true, avoidFor: c => WindowsTweaks.IsDualCcdX3D(c) ? "X3D" : null);
        var usb = Make("usbsuspend", weight: 3, laptopCaution: true);
        var gamedvr = Make("gamedvr", weight: 6);
        var coreparking = Make("coreparking", weight: 1, safety: TweakSafety.Moderate, impact: TweakImpact.Situational, laptopCaution: true);

        // 1. TweaksViewModel.ApplyRecommended: no código atual aplica power/usbsuspend em 7950X3D/notebook
        var vm = new ThgOptimization.ViewModels.TweaksViewModel(new ThgOptimization.ViewModels.TweaksServices(
            () => new[] { power, usb, gamedvr, coreparking },
            new AppSettings(),
            () => { },
            (_, _, _, _) => Task.FromResult(true),
            (_, _) => { }));
        await vm.ApplyRecommendedCommand.ExecuteAsync(null);
        Assert.DoesNotContain("power", applied);

        // 2. TURBO (CheckTweak): no código atual deixa coreparking (Safety=Moderate) entrar em InTurbo
        var turboCoreParking = GamerAudit.CheckTweak(coreparking, DesktopCpu, false);
        Assert.False(turboCoreParking.InTurbo);

        // 3. GAME BOOST: no código atual deixa coreparking (Safety=Moderate) entrar na sessão
        var boostDesktop = GameBoostSession.SelectSessionTweaks(new[] { power, usb, gamedvr, coreparking }, DesktopCpu, isLaptop: false)
            .Select(t => t.Id).ToList();
        Assert.DoesNotContain("coreparking", boostDesktop);
    }

    [Theory]
    [InlineData("AMD Ryzen 7 9800X3D", false, false, false, new[] { "power", "usbsuspend", "nvmepm", "pcieaspm", "gamedvr", "gamemode" }, new[] { "power", "usbsuspend", "nvmepm", "pcieaspm", "gamedvr", "gamemode", "timerres" })]
    [InlineData("Intel Core i5-12400F", false, false, false, new[] { "power", "usbsuspend", "nvmepm", "pcieaspm", "gamedvr", "gamemode" }, new[] { "power", "usbsuspend", "nvmepm", "pcieaspm", "gamedvr", "gamemode", "timerres" })]
    [InlineData("AMD Ryzen 7 7840HS", true, false, false, new[] { "gamedvr", "gamemode" }, new[] { "gamedvr", "gamemode", "timerres" })]
    [InlineData("AMD Ryzen 9 7950X3D", false, false, true, new[] { "usbsuspend", "nvmepm", "pcieaspm", "gamedvr", "gamemode" }, new[] { "usbsuspend", "nvmepm", "pcieaspm", "gamedvr", "gamemode", "timerres" })]
    [InlineData("Intel Core i9-14900K", false, true, false, new[] { "power", "usbsuspend", "nvmepm", "pcieaspm", "gamedvr", "gamemode" }, new[] { "power", "usbsuspend", "nvmepm", "pcieaspm", "gamedvr", "gamemode", "timerres" })]
    [InlineData("", false, false, false, new string[0], new string[0])]
    public async Task L037_matrix_matches_across_recommended_turbo_and_boost(
        string cpuName,
        bool isLaptop,
        bool isHybrid,
        bool isDualX3d,
        string[] expectedNonRestart,
        string[] expectedTurbo)
    {
        var writes = new List<string>();
        var state = new Dictionary<string, bool>(StringComparer.Ordinal);
        Tweak Make(string id, int weight = 3, TweakSafety safety = TweakSafety.Safe, TweakImpact impact = TweakImpact.Medium,
            bool laptopCaution = false, bool restart = false, bool avoidDualX3d = false, bool avoidHybrid = false,
            Func<string, string?>? avoidFor = null, bool antiCheatSafe = true)
        {
            state[id] = false;
            return new Tweak
            {
                Id = id, Title = id, Weight = weight, Safety = safety, Impact = impact,
                LaptopCaution = laptopCaution, NeedsRestart = restart,
                AvoidDualCcdX3d = avoidDualX3d, AvoidHybridCpu = avoidHybrid,
                AvoidFor = avoidFor ?? (_ => null), AntiCheatSafe = antiCheatSafe,
                Read = () => state[id],
                Write = (on, _) => { writes.Add(id); state[id] = on; },
                Restore = _ => state[id] = false,
            };
        }

        List<Tweak> Catalog() => new()
        {
            Make("power", weight: 6, laptopCaution: true, avoidDualX3d: true, avoidFor: c => WindowsTweaks.IsDualCcdX3D(c) ? "X3D" : null),
            Make("usbsuspend", weight: 3, laptopCaution: true),
            Make("nvmepm", weight: 2, laptopCaution: true),
            Make("pcieaspm", weight: 3, laptopCaution: true),
            Make("gamedvr", weight: 6),
            Make("gamemode", weight: 5),
            Make("timerres", weight: 2, restart: true),
            Make("coreparking", weight: 1, safety: TweakSafety.Moderate, impact: TweakImpact.Situational, laptopCaution: true, avoidDualX3d: true, avoidHybrid: true),
            Make("hags", weight: 5, restart: true, safety: TweakSafety.Moderate, impact: TweakImpact.Situational),
            Make("thread.director", weight: 0, impact: TweakImpact.Situational, laptopCaution: true),
            Make("gpumsi", weight: 0, impact: TweakImpact.Situational, restart: true),
            Make("clean.copilot", weight: 1),
            Make("unsafe.ac", weight: 3, antiCheatSafe: false),
        };

        var ctx = TweakEligibilityContext.Create(cpuName, isLaptop, isHybrid, isDualX3d);

        // 1. Entrada Ajustes ("Aplicar recomendados")
        writes.Clear();
        var recTweaks = Catalog();
        var recVm = new ThgOptimization.ViewModels.TweaksViewModel(new ThgOptimization.ViewModels.TweaksServices(
            () => recTweaks, new AppSettings(), () => { }, (_, _, _, _) => Task.FromResult(true), (_, _) => { }, () => ctx));
        await recVm.ApplyRecommendedCommand.ExecuteAsync(null);
        Assert.Equal(expectedNonRestart, writes);

        // 2. Entrada GAME BOOST (sessão + contagem de pendentes no TURBO)
        writes.Clear();
        foreach (var k in state.Keys.ToList()) state[k] = false;
        var boostSettings = new AppSettings();
        var boostTweaks = Catalog();
        var boostRes = GameBoostSession.Apply(boostSettings, boostTweaks, ctx);
        Assert.Equal(expectedNonRestart, writes);
        Assert.Equal(expectedNonRestart.Length, boostRes.Applied);
        int expectedRestartCount = expectedTurbo.Count(id => !expectedNonRestart.Contains(id));
        Assert.Equal(expectedRestartCount, boostRes.RestartPending);

        // 3. Entrada TURBO (GamerAudit.CheckTweak / InTurbo + FixAll)
        writes.Clear();
        var turboTweaks = Catalog();
        var turboChecks = turboTweaks.Select(t => GamerAudit.CheckTweak(t, ctx)).ToList();
        var inTurboIds = turboChecks.Where(c => c.InTurbo).Select(c => c.Id["tweak.".Length..]).ToArray();
        Assert.Equal(expectedTurbo, inTurboIds);

        var auditVm = new ThgOptimization.ViewModels.AuditViewModel(
            new ThgOptimization.ViewModels.AuditServices(() => turboChecks, new AppSettings(), () => { }, (_, _, _, _) => Task.FromResult(true), (_, _) => { }),
            "TURBO", "TURBO", "…", security: false, canFix: true);
        await auditVm.Run();
        await auditVm.FixAllCommand.ExecuteAsync(null);
        Assert.Equal(expectedTurbo, writes);
    }

    [Fact]
    public void L037_real_definitions_matrix_blocks_cautions_and_zero_weight_tweaks()
    {
        var defs = WindowsTweaks.Definitions();
        var desktop = TweakEligibilityContext.Create("AMD Ryzen 7 9800X3D", isLaptop: false, isHybridCpu: false, isDualCcdX3d: false);
        var laptop = TweakEligibilityContext.Create("Intel Core i5-12400F", isLaptop: true, isHybridCpu: false, isDualCcdX3d: false);
        var x3dDual = TweakEligibilityContext.Create("AMD Ryzen 9 7950X3D", isLaptop: false, isHybridCpu: false, isDualCcdX3d: true);
        var hybrid = TweakEligibilityContext.Create("Intel Core i9-14900K", isLaptop: false, isHybridCpu: true, isDualCcdX3d: false);
        var unknown = TweakEligibilityContext.Unknown;

        foreach (var mode in new[] { TweakEligibilityMode.Recommended, TweakEligibilityMode.Turbo, TweakEligibilityMode.GameBoostSession })
        {
            Assert.All(defs, t => Assert.False(TweakEligibility.Evaluate(t, unknown, mode).Eligible));

            var deskIds = defs.Where(t => TweakEligibility.Evaluate(t, desktop, mode).Eligible).Select(t => t.Id).ToHashSet();
            var lapIds = defs.Where(t => TweakEligibility.Evaluate(t, laptop, mode).Eligible).Select(t => t.Id).ToHashSet();
            var x3dIds = defs.Where(t => TweakEligibility.Evaluate(t, x3dDual, mode).Eligible).Select(t => t.Id).ToHashSet();
            var hybIds = defs.Where(t => TweakEligibility.Evaluate(t, hybrid, mode).Eligible).Select(t => t.Id).ToHashSet();

            Assert.Contains("power", deskIds);
            Assert.Contains("power", hybIds);
            Assert.DoesNotContain("power", lapIds);
            Assert.DoesNotContain("power", x3dIds);

            foreach (var batterySensitive in new[] { "power", "usbsuspend", "nvmepm", "nvmeapst", "pcieaspm" })
                Assert.DoesNotContain(batterySensitive, lapIds);

            foreach (var excludedEverywhere in new[] { "coreparking", "hags", "thread.director", "gpumsi", "iomsi", "autohdr", "mmcss", "netthrottle", "powerthrottling", "mpo", "interruptsteering", "inputqueues" })
            {
                Assert.DoesNotContain(excludedEverywhere, deskIds);
                Assert.DoesNotContain(excludedEverywhere, lapIds);
                Assert.DoesNotContain(excludedEverywhere, x3dIds);
                Assert.DoesNotContain(excludedEverywhere, hybIds);
            }
        }
    }
}
