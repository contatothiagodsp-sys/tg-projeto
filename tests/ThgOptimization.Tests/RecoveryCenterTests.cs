using ThgOptimization.Core.Performance;
using Xunit;

namespace ThgOptimization.Tests;

public class RecoveryCenterTests
{
    [Theory]
    [InlineData("power.plan", RecoveryCenter.Windows)]
    [InlineData("display.\\\\.\\DISPLAY1", RecoveryCenter.Displays)]
    [InlineData("sec.smartscreen", RecoveryCenter.Shield)]
    [InlineData("guardian.pua", RecoveryCenter.Shield)]
    [InlineData("nv.profile.cs2", RecoveryCenter.Nvidia)]
    [InlineData("net.dns", RecoveryCenter.Dns)]
    [InlineData("comp.irq@SYSTEM\\x", RecoveryCenter.Competitive)]
    [InlineData("comp.prof.ifeo.CpuPriorityClass@game.exe", RecoveryCenter.Competitive)]
    [InlineData("clean.xbox", RecoveryCenter.Cleanup)]
    [InlineData("oled.autohide", RecoveryCenter.Oled)]
    public void Keys_fall_in_the_page_that_owns_them(string key, string group) =>
        Assert.Equal(group, RecoveryCenter.GroupOf(key));

    [Theory]
    [InlineData("ddu.backup")]
    [InlineData("sec.sched.w32")]
    public void Keys_with_their_own_undo_are_left_out(string key) => Assert.Null(RecoveryCenter.GroupOf(key));

    [Fact]
    public void Items_count_per_group_and_keep_empty_groups()
    {
        var items = RecoveryCenter.Items(new[] { "power.plan", "mouse.accel", "sec.smartscreen", "ddu.backup", "net.dns" });
        Assert.Equal(2, items.Single(i => i.Id == RecoveryCenter.Windows).Count);
        Assert.Equal(1, items.Single(i => i.Id == RecoveryCenter.Shield).Count);
        Assert.Equal(1, items.Single(i => i.Id == RecoveryCenter.Dns).Count);
        Assert.Equal(0, items.Single(i => i.Id == RecoveryCenter.Nvidia).Count);
        Assert.Equal(8, items.Count);
    }

    [Fact]
    public void Unknown_group_is_reported_not_thrown()
    {
        var failed = RecoveryCenter.Restore("nada", new AppSettings(), Array.Empty<Tweak>());
        Assert.Single(failed);
    }

    [Fact]
    public void L005a_empty_restorer_list_conserves_backups_and_reports_failure_across_retries()
    {
        var s = new AppSettings();
        s.TweakBackup["clean.diagtrack"] = "2";
        s.TweakBackup["comp.timer"] = "True|True";
        s.TweakBackup["power"] = "381b4222-f694-41f0-9685-ff5bb260df2e";
        s.TweakBackup["chave.desconhecida"] = "v1";

        // Simula o que a tela fazia antes: ctx.Tweaks = WindowsTweaks.All() (sem clean.* nem comp.*),
        // e lista vazia para Windows.
        var emptyTweaks = Array.Empty<Tweak>();

        var cleanFailed1 = RecoveryCenter.Restore(RecoveryCenter.Cleanup, s, emptyTweaks);
        var cleanFailed2 = RecoveryCenter.Restore(RecoveryCenter.Cleanup, s, emptyTweaks);
        Assert.NotEmpty(cleanFailed1);
        Assert.NotEmpty(cleanFailed2);
        Assert.Equal("2", s.TweakBackup["clean.diagtrack"]);

        var compFailed1 = RecoveryCenter.Restore(RecoveryCenter.Competitive, s, emptyTweaks);
        var compFailed2 = RecoveryCenter.Restore(RecoveryCenter.Competitive, s, emptyTweaks);
        Assert.NotEmpty(compFailed1);
        Assert.NotEmpty(compFailed2);
        Assert.Equal("True|True", s.TweakBackup["comp.timer"]);

        var winFailed1 = RecoveryCenter.Restore(RecoveryCenter.Windows, s, emptyTweaks);
        var winFailed2 = RecoveryCenter.Restore(RecoveryCenter.Windows, s, emptyTweaks);
        Assert.NotEmpty(winFailed1);
        Assert.NotEmpty(winFailed2);
        Assert.Equal("381b4222-f694-41f0-9685-ff5bb260df2e", s.TweakBackup["power"]);
        Assert.Equal("v1", s.TweakBackup["chave.desconhecida"]);
    }

    [Fact]
    public void L005b_restore_catalog_covers_legacy_and_cleanup_without_exposing_them_in_All()
    {
        var s = new AppSettings { AutoGameMode = true, GameModeTimer = true };
        var shownIds = WindowsTweaks.All().Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("clean.diagtrack", shownIds);
        Assert.DoesNotContain("comp.hpet", shownIds);
        Assert.DoesNotContain("comp.timer", shownIds);

        var catalogIds = WindowsTweaks.RestoreCatalog(s).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("clean.diagtrack", catalogIds);
        Assert.Contains("inputqueues", catalogIds);
        Assert.Contains("thread.director", catalogIds);
        Assert.Contains("comp.hpet", catalogIds);
        Assert.Contains("comp.timer", catalogIds);
        Assert.Contains("comp.ulps", catalogIds);
        Assert.Contains("gpumsi", catalogIds);

        // Chave conhecida (comp.timer) + chave desconhecida no catálogo:
        // a conhecida é restaurada e a desconhecida é conservada com pendência reportada.
        s.TweakBackup["comp.timer"] = "False|False";
        s.TweakBackup["comp.legado.desconhecido"] = "valor-antigo";
        var failed = RecoveryCenter.Restore(RecoveryCenter.Competitive, s);
        Assert.False(s.AutoGameMode);
        Assert.False(s.GameModeTimer);
        Assert.NotEmpty(failed);
        Assert.Equal("valor-antigo", s.TweakBackup["comp.legado.desconhecido"]);
    }
}
