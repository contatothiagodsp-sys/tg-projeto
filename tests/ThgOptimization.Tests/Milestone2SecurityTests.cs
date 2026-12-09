using System.IO;
using System.Text.Json;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

public sealed class Milestone2SecurityTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thg-m2-" + Guid.NewGuid().ToString("N"));
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    public Milestone2SecurityTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void CryptoVault_bak_uses_logical_context_name_and_blocks_downgrade_when_strict()
    {
        using var vault = CryptoVault.ForDirectory(_dir, "S-1-5-21-M2");
        string settings = Path.Combine(_dir, "settings.json");

        vault.WriteJsonAtomic(settings, new { Theme = "dark", V = 1 }, VaultPurpose.Settings, JsonOpts, keepBackup: true, contextName: "settings.json");
        vault.WriteJsonAtomic(settings, new { Theme = "obsidian", V = 2 }, VaultPurpose.Settings, JsonOpts, keepBackup: true, contextName: "settings.json");

        string bak = settings + ".bak";
        Assert.True(File.Exists(bak));

        // Sem contexto lógico explicitado falharia no AAD ("settings.json.bak" != "settings.json").
        var wrongAad = vault.ReadJsonCompat<Dictionary<string, JsonElement>>(bak, VaultPurpose.Settings, JsonOpts);
        Assert.True(wrongAad.Tampered);

        // Com contextName "settings.json", o .bak descriptografa perfeitamente.
        var okBak = vault.ReadJsonCompat<Dictionary<string, JsonElement>>(bak, VaultPurpose.Settings, JsonOpts, contextName: "settings.json");
        Assert.False(okBak.Tampered);
        Assert.Equal("dark", okBak.Value!["Theme"].GetString());

        // Em modo strict (allowLegacyPlaintext: false), downgrade para texto claro é recusado.
        File.WriteAllText(settings, """{"Theme":"light","V":99}""");
        var downgrade = vault.ReadJsonCompat<Dictionary<string, JsonElement>>(settings, VaultPurpose.Settings, JsonOpts, contextName: "settings.json", allowLegacyPlaintext: false);
        Assert.True(downgrade.Tampered);
        Assert.Null(downgrade.Value);
    }

    [Fact]
    public void AppSettings_splits_into_backups_settings_and_sessions_and_migrates_v2()
    {
        using var vault = CryptoVault.ForDirectory(_dir, "S-1-5-21-M2SPLIT");
        var v2 = new AppSettings { ThemeMode = ThemeModes.Obsidian };
        v2.TweakBackup["opt.hags"] = "d:1";
        v2.BenchRuns.Add(new BenchRun(DateTime.UtcNow, 15000, 2200, true, "Ryzen 7 9800X3D"));
        vault.WriteJsonAtomic(Path.Combine(_dir, "settings.json"), v2, VaultPurpose.Settings, new JsonSerializerOptions { WriteIndented = true }, contextName: "settings.json");

        var loaded = AppSettings.LoadFrom(_dir, vault);
        Assert.Equal(ThemeModes.Obsidian, loaded.ThemeMode);
        Assert.Equal("d:1", loaded.TweakBackup["opt.hags"]);
        Assert.Single(loaded.BenchRuns);

        Assert.True(File.Exists(Path.Combine(_dir, "backups.json")));
        Assert.True(File.Exists(Path.Combine(_dir, "sessions.json")));
        Assert.True(File.Exists(Path.Combine(_dir, "settings.json")));
        Assert.True(File.Exists(Path.Combine(_dir, ".vault-migrated")));

        // Substituir settings.json por texto claro depois da migração não sobrescreve as configurações legítimas.
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """{"ThemeMode":"light"}""");
        var afterDowngrade = AppSettings.LoadFrom(_dir, vault);
        Assert.Equal(ThemeModes.Obsidian, afterDowngrade.ThemeMode);
    }

    [Fact]
    public void DriverManager_PublisherMatches_parses_X500_DN_without_substring_spoofing()
    {
        Assert.True(DriverManager.PublisherMatches("CN=NVIDIA Corporation, O=\"NVIDIA Corporation\", L=Santa Clara, S=California, C=US", "NVIDIA Corporation"));
        Assert.True(DriverManager.PublisherMatches("CN=\"Advanced Micro Devices, Inc.\", O=\"Advanced Micro Devices, Inc.\"", "Advanced Micro Devices, Inc."));
        Assert.False(DriverManager.PublisherMatches("CN=Evil Corporation, O=Advanced Micro Devices Falso Ltda", "Advanced Micro Devices", "Advanced Micro Devices, Inc."));
        Assert.False(DriverManager.PublisherMatches("OU=NVIDIA Corporation, CN=Other", "NVIDIA Corporation"));
    }

    [Fact]
    public void NativeBuffer_concurrent_dispose_never_throws_or_double_frees()
    {
        var buf = NativeBuffer.TryAlloc(4096);
        Assert.NotNull(buf);
        Parallel.For(0, 16, _ => buf!.Dispose());
        Assert.True(buf!.IsDisposed);
    }

    [Fact]
    public void CrashReporter_Sanitize_preserves_tHgOptimization_when_username_is_tHg()
    {
        string trace = @"at C:\Program Files\tHgOptimization\tHgOptimization.dll accessing C:\Users\tHg\AppData\settings.json by tHg on PC-THG";
        string clean = CrashReporter.Sanitize(trace, "tHg", @"C:\Users\tHg", "PC-THG");
        Assert.Contains("tHgOptimization", clean);
        Assert.Contains("%PERFIL%", clean);
        Assert.DoesNotContain("by tHg", clean);
        Assert.Contains("%PC%", clean);
    }

    [Fact]
    public void Unelevated_allows_windowsdefender_and_ms_settings_without_double_slash()
    {
        Assert.True(Unelevated.IsLauncherUri("windowsdefender:"));
        Assert.True(Unelevated.IsLauncherUri("windowsdefender://coreisolation"));
        Assert.True(Unelevated.IsLauncherUri("ms-settings:windowsupdate"));
        Assert.False(Unelevated.IsLauncherUri("file:///c:/windows/notepad.exe"));
    }

    [Fact]
    public void VerifiedLaunch_preserves_file_on_unverifiable_transient_error()
    {
        string tmp = Path.Combine(_dir, "driver.exe");
        File.WriteAllText(tmp, "dummy");
        var ex = Assert.Throws<LaunchRefusedException>(() =>
            VerifiedLaunch.Run<bool>(tmp, _ => throw new UnverifiableSignatureException("CRL offline"), () => true, deleteRefused: true));
        Assert.True(ex.Locked);
        Assert.True(File.Exists(tmp));
    }
}
