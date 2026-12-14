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
}
