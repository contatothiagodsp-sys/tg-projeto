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
}
