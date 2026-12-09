using System.IO;
using System.Text.Json;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

/// <summary>3.1.0: restaurações que não perdem o valor original e cofre que não escreve por cima do que não leu.</summary>
public sealed class RestoreSafety310Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thg-310-" + Guid.NewGuid().ToString("N"));

    public RestoreSafety310Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Mouse_restore_uses_backup_and_falls_back_to_windows_defaults()
    {
        var empty = new SettingsMap { ["mouse.MouseSpeed"] = null };
        Assert.Equal(new[] { "1", "6", "10" }, WindowsTweaks.MouseRestoreValues(empty));

        var saved = new SettingsMap { ["mouse.MouseSpeed"] = "2", ["mouse.MouseThreshold1"] = "", ["mouse.MouseThreshold2"] = "12" };
        Assert.Equal(new[] { "2", "6", "12" }, WindowsTweaks.MouseRestoreValues(saved));
    }

    [Theory]
    [InlineData("Yes", "yes")]
    [InlineData("Sim", "yes")]
    [InlineData("Ja", "yes")]
    [InlineData("Oui", "yes")]
    [InlineData("No", "no")]
    [InlineData("Não", "no")]
    [InlineData("Nein", "no")]
    [InlineData("Non", "no")]
    [InlineData("Talvez", null)]
    public void BcdState_understands_translated_values_and_refuses_unknown_words(string raw, string? expected)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["disabledynamictick"] = raw };
        Assert.Equal(expected, WindowsTweaks.BcdState(d, "disabledynamictick"));
        Assert.Equal("<ausente>", WindowsTweaks.BcdState(d, "useplatformclock"));
    }

    [Fact]
    public void Unreadable_backups_are_set_aside_instead_of_overwritten()
    {
        using var vault = CryptoVault.ForDirectory(_dir, "S-1-5-21-310");
        var st = new AppSettings();
        st.TweakBackup["opt.hags"] = "d:1";
        vault.WriteJsonAtomic(Path.Combine(_dir, "settings.json"), st, VaultPurpose.Settings, new JsonSerializerOptions(), contextName: "settings.json");
        string backups = Path.Combine(_dir, "backups.json");
        File.WriteAllBytes(backups, new byte[] { 0x01, 0x02, 0x03, 0xFF, 0x00, 0x7B });

        AppSettings.LoadFrom(_dir, vault);

        var aside = Directory.GetFiles(_dir, "backups.json.ilegivel-*");
        Assert.Single(aside);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03, 0xFF, 0x00, 0x7B }, File.ReadAllBytes(aside[0]));
    }
}
