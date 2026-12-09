using ThgOptimization;
using Xunit;

namespace ThgOptimization.Tests;

public class GlobalHotkeysTests
{
    [Fact]
    public void Defaults_apply_when_settings_are_zero()
    {
        var s = new AppSettings();
        Assert.Equal(new HotkeyBinding(GlobalHotkeys.ModCtrl | GlobalHotkeys.ModShift, 0x4F), GlobalHotkeys.Get(s, HotkeyAction.Overlay));
        Assert.Equal("Ctrl + Shift + O", GlobalHotkeys.Text(GlobalHotkeys.Get(s, HotkeyAction.Overlay)));
        Assert.Equal("Ctrl + Shift + F10", GlobalHotkeys.Text(GlobalHotkeys.Get(s, HotkeyAction.Measure)));
    }

    [Fact]
    public void Defaults_do_not_collide()
    {
        var s = new AppSettings();
        var all = GlobalHotkeys.All.Select(a => GlobalHotkeys.Get(s, a)).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
        foreach (var a in GlobalHotkeys.All)
        {
            var b = GlobalHotkeys.Get(s, a);
            Assert.Null(GlobalHotkeys.Validate(b.Mods, b.Vk));
        }
    }

    [Fact]
    public void Legacy_overlay_hotkey_from_1x_is_kept()
    {
        // 1.x gravava 0x8000 para "sem modificador" (tecla F sozinha).
        var s = new AppSettings { OverlayHotkeyMods = 0x8000, OverlayHotkeyVk = 0x77 };
        Assert.Equal(new HotkeyBinding(0, 0x77), GlobalHotkeys.Get(s, HotkeyAction.Overlay));
        Assert.Equal("F8", GlobalHotkeys.Text(GlobalHotkeys.Get(s, HotkeyAction.Overlay)));
    }

    [Fact]
    public void Set_reset_and_disable_round_trip()
    {
        var s = new AppSettings();
        GlobalHotkeys.Set(s, HotkeyAction.Boost, GlobalHotkeys.ModAlt, 0x42);
        Assert.Equal(new HotkeyBinding(GlobalHotkeys.ModAlt, 0x42), GlobalHotkeys.Get(s, HotkeyAction.Boost));

        GlobalHotkeys.Set(s, HotkeyAction.Boost, 0, 0x75);
        Assert.Equal(new HotkeyBinding(0, 0x75), GlobalHotkeys.Get(s, HotkeyAction.Boost));

        GlobalHotkeys.Disable(s, HotkeyAction.Boost);
        Assert.True(GlobalHotkeys.Get(s, HotkeyAction.Boost).Disabled);
        Assert.Equal("Desligado", GlobalHotkeys.Text(GlobalHotkeys.Get(s, HotkeyAction.Boost)));

        GlobalHotkeys.Reset(s, HotkeyAction.Boost);
        Assert.Equal(GlobalHotkeys.Default(HotkeyAction.Boost), GlobalHotkeys.Get(s, HotkeyAction.Boost));
    }

    [Theory]
    [InlineData(0u, 0x41u)]          // letra sozinha atrapalha o jogo
    [InlineData(0x0004u, 0x41u)]     // Shift + letra atrapalha a digitação
    [InlineData(0x0002u, 0x7Bu)]     // F12 reservada
    [InlineData(0x0008u | 0x0002u, 0x41u)] // Win
    [InlineData(0x0001u, 0x73u)]     // Alt + F4
    [InlineData(0x0002u, 0x0Du)]     // Enter não serve
    public void Validate_rejects_bad_combinations(uint mods, uint vk) =>
        Assert.NotNull(GlobalHotkeys.Validate(mods, vk));

    [Theory]
    [InlineData(0u, 0x78u)]          // F9 sozinha
    [InlineData(0x0002u | 0x0004u, 0x4Fu)]
    [InlineData(0x0001u, 0x31u)]     // Alt + 1
    public void Validate_accepts_good_combinations(uint mods, uint vk) =>
        Assert.Null(GlobalHotkeys.Validate(mods, vk));

    [Fact]
    public void Conflict_with_other_action_is_reported()
    {
        var s = new AppSettings();
        var overlay = GlobalHotkeys.Get(s, HotkeyAction.Overlay);
        Assert.Equal(HotkeyAction.Overlay, GlobalHotkeys.ConflictWith(s, HotkeyAction.Boost, overlay.Mods, overlay.Vk));
        Assert.Null(GlobalHotkeys.ConflictWith(s, HotkeyAction.Overlay, overlay.Mods, overlay.Vk));
    }

    [Fact]
    public void Ids_round_trip()
    {
        foreach (var a in GlobalHotkeys.All)
            Assert.Equal(a, GlobalHotkeys.FromId(GlobalHotkeys.Id(a)));
        Assert.Null(GlobalHotkeys.FromId(0));
    }
}
