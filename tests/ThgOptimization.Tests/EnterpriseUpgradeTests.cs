using System.IO;
using System.Text.Json;
using ThgOptimization.Core.Hardware;
using ThgOptimization.Core.Security;
using ThgOptimization.Core.Software;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

public class CryptoVaultTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thg-vault-test-" + Guid.NewGuid().ToString("N"));
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    private sealed record SampleDoc(string Name, int Count);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void RoundTrip_encrypts_at_rest_and_decrypts_losslessly()
    {
        using var vault = CryptoVault.ForDirectory(_dir, "S-1-5-21-TEST");
        string file = Path.Combine(_dir, "doc.json");
        var doc = new SampleDoc("tHg-Gamer", 42);

        vault.WriteJsonAtomic(file, doc, VaultPurpose.Settings, JsonOpts);
        byte[] raw = File.ReadAllBytes(file);
        Assert.DoesNotContain((byte)'{', raw.Take(4));
        Assert.True(CryptoVault.IsVaultBlob(raw));

        var read = vault.ReadJsonCompat<SampleDoc>(file, VaultPurpose.Settings, JsonOpts);
        Assert.False(read.Tampered);
        Assert.False(read.WasLegacyPlaintext);
        Assert.Equal(doc, read.Value);
    }

    [Fact]
    public void Tampered_blob_is_detected()
    {
        using var vault = CryptoVault.ForDirectory(_dir, "S-1-5-21-TEST");
        string file = Path.Combine(_dir, "tamper.json");
        vault.WriteJsonAtomic(file, new SampleDoc("Clean", 7), VaultPurpose.Intelligence, JsonOpts);

        byte[] raw = File.ReadAllBytes(file);
        raw[^1] ^= 0xFF;
        File.WriteAllBytes(file, raw);

        var read = vault.ReadJsonCompat<SampleDoc>(file, VaultPurpose.Intelligence, JsonOpts);
        Assert.True(read.Tampered);
        Assert.Null(read.Value);
    }

    [Fact]
    public void Plaintext_legacy_json_migrates_cleanly()
    {
        using var vault = CryptoVault.ForDirectory(_dir, "S-1-5-21-TEST");
        string file = Path.Combine(_dir, "legacy.json");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(file, """{"Name":"Legacy","Count":99}""");

        var read = vault.ReadJsonCompat<SampleDoc>(file, VaultPurpose.Settings, JsonOpts);
        Assert.True(read.WasLegacyPlaintext);
        Assert.False(read.Tampered);
        Assert.Equal(new SampleDoc("Legacy", 99), read.Value);
    }

    [Fact]
    public void ProtectSecret_and_UnprotectSecret_round_trip()
    {
        using var vault = CryptoVault.ForDirectory(_dir, "S-1-5-21-TEST");
        string cipher = vault.ProtectSecret("my-api-token-123", "GroqKey");
        Assert.StartsWith("thgv1:", cipher);
        Assert.DoesNotContain("my-api-token-123", cipher);
        Assert.Equal("my-api-token-123", vault.UnprotectSecret(cipher, "GroqKey"));
        Assert.Null(vault.UnprotectSecret(cipher, "WrongFieldName"));
    }
}

public class NistThreatGuardianTests
{
    [Fact]
    public void Scan_returns_well_formed_nist_report()
    {
        var report = NistThreatGuardian.Scan();
        Assert.NotNull(report);
        Assert.InRange(report.RiskScore, 0, 100);
        Assert.False(string.IsNullOrWhiteSpace(report.Headline));
        Assert.False(string.IsNullOrWhiteSpace(report.Summary));
        Assert.NotNull(report.Findings);
        foreach (var f in report.Findings)
        {
            Assert.False(string.IsNullOrWhiteSpace(f.NistFunction));
            Assert.False(string.IsNullOrWhiteSpace(f.Title));
            Assert.False(string.IsNullOrWhiteSpace(f.PlainExplanation));
            Assert.False(string.IsNullOrWhiteSpace(f.RecommendedAction));
            Assert.True(Enum.IsDefined(f.Level));
            Assert.True(Enum.IsDefined(f.Action));
        }
    }
}

public class GpuAndSoftwareCompatibilityTests
{
    [Fact]
    public void GpuCapabilities_supports_legacy_modern_and_mobile_gpus_across_vendors()
    {
        var rx580 = GpuCapabilities.Detect("AMD Radeon RX 580", "AMD", null, 8UL << 30);
        Assert.Equal("AMD", rx580.Vendor);
        Assert.False(rx580.SupportsRebar);
        Assert.False(rx580.SupportsHags);
        Assert.False(rx580.SupportsDxr);
        Assert.Equal(DriverLifecycle.LegacyBranch, rx580.DriverLifecycle);

        var rtx5090 = GpuCapabilities.Detect("NVIDIA GeForce RTX 5090", "NVIDIA", null, 32UL << 30);
        Assert.True(rtx5090.IsRtx);
        Assert.True(rtx5090.SupportsRebar);
        Assert.True(rtx5090.SupportsHags);
        Assert.True(rtx5090.SupportsDxr);
        Assert.Equal(VramTier.Large, rtx5090.VramTier);

        var arcB580 = GpuCapabilities.Detect("Intel Arc B580 Graphics", "Intel", null, 12UL << 30);
        Assert.Equal("Intel", arcB580.Vendor);
        Assert.True(arcB580.IsDiscrete);
        Assert.True(arcB580.SupportsRebar);
        Assert.True(arcB580.SupportsDxr);

        var rx9070Laptop = GpuCapabilities.Detect("NVIDIA GeForce RTX 4060 Laptop GPU", "NVIDIA", null, 8UL << 30);
        Assert.True(rx9070Laptop.IsMobile);
    }

    [Fact]
    public void GpuSpecDb_distinguishes_rx_7900_gre_from_xtx()
    {
        var gre = GpuSpecDb.LookupByName("AMD Radeon RX 7900 GRE");
        var xtx = GpuSpecDb.LookupByName("AMD Radeon RX 7900 XTX");
        Assert.NotNull(gre);
        Assert.NotNull(xtx);
        Assert.NotEqual(gre!.Shaders, xtx!.Shaders);
        Assert.True(gre.Shaders < xtx.Shaders);
    }

    [Fact]
    public void GameCatalog_handles_laptop_gpus_and_unmatched_cpu_names()
    {
        Assert.Equal("Custom", GameCatalog.ShortCpuName("Custom CPU"));
        Assert.Equal("Zenbook", GameCatalog.ShortCpuName("Zenbook"));
        Assert.Equal("Ryzen 7 9800X3D", GameCatalog.ShortCpuName("AMD Ryzen 7 9800X3D 8-Core Processor"));

        double? desktop4070 = GameCatalog.GpuPerf("NVIDIA GeForce RTX 4070");
        double? maxQ = GameCatalog.GpuPerf("NVIDIA GeForce RTX 4070 Max-Q");
        Assert.NotNull(desktop4070);
        Assert.NotNull(maxQ);
        Assert.True(maxQ!.Value < desktop4070!.Value);
    }

    [Fact]
    public void SoftwareKnowledgeDb_protects_anticheats_and_flags_conflicts()
    {
        Assert.True(SoftwareKnowledgeDb.IsNeverOpenHandle("vgc"));
        Assert.True(SoftwareKnowledgeDb.IsNeverKill("EasyAntiCheat_EOS"));
        Assert.True(SoftwareKnowledgeDb.IsNeverSuspend("BEService"));

        var caps = GpuCapabilities.Detect("NVIDIA GeForce RTX 3070", "NVIDIA", null, 8UL << 30);
        var conflicts = SoftwareConflictEngine.Analyze(
            new[] { "Discord", "Overwolf", "NVIDIA Overlay", "FanControl" },
            caps,
            tHgOverlayActive: true,
            tHgFansActive: true);

        Assert.Contains(conflicts, c => c.Id == "sw.overlays");
        Assert.Contains(conflicts, c => c.Id == "sw.fans");
    }

    [Theory]
    [InlineData("25.10.2", "25.9.1", 1)]
    [InlineData("566.14", "572.02", -1)]
    [InlineData("32.0.101.6647", "32.0.101.6647", 0)]
    public void GpuDriverStatus_CompareVersions_handles_multi_segment_versions(string a, string b, int sign)
    {
        int cmp = GpuDriverStatus.CompareVersions(a, b);
        Assert.Equal(sign, Math.Sign(cmp));
    }
}

public class RuntimeSafetyUpgradesTests
{
    private static FanChannelView FanView(string source) =>
        new(new FanOutput("id", "chip", "fan", _ => { }, () => { }, () => ""),
            new FanChannelSettings { Preset = "silent", Source = source });

    [Fact]
    public void FanCurves_enforces_gpu_thermal_failsafe_and_failclosed_max_source()
    {
        var g = new FanSettings { RiseRate = 100, FallRate = 100, FallDelayS = 0, HysteresisC = 0 };

        var gpuFan = FanView("gpu");
        FanCurves.Step(gpuFan, g, cpu: 45f, gpu: 88f, dt: 1.0);
        Assert.Equal(100, gpuFan.Duty, 2);

        var maxFan = FanView("max");
        FanCurves.Step(maxFan, g, cpu: 50f, gpu: null, dt: 1.0);
        Assert.Equal(100, maxFan.Duty, 2);
    }

    [Fact]
    public void NetExtra_ComputeJitter_uses_unsorted_sequential_deltas()
    {
        double jitter = NetExtra.ComputeJitter(new double[] { 10, 50, 10, 50 });
        Assert.Equal(40, jitter, 2);
    }

    [Fact]
    public async Task AppSettings_supports_concurrent_save_and_read()
    {
        var st = new AppSettings();
        var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
        {
            for (int k = 0; k < 15; k++)
            {
                st.Mutate(() => st.AdvancedMode = (k + i) % 2 == 0);
                _ = st.Read(x => x.AdvancedMode);
            }
        }));
        await Task.WhenAll(tasks);
    }
}

public class Round2EnterpriseTests
{
    [Fact]
    public void ThreatGuardian_FirewallRuleName_is_deterministic_sha256()
    {
        string a = NistThreatGuardian.FirewallRuleName(@"C:\Users\Gamer\AppData\Roaming\evil.exe");
        string b = NistThreatGuardian.FirewallRuleName(@"c:/users/gamer/appdata/roaming/EVIL.EXE");
        Assert.Equal(a, b);
        Assert.StartsWith("tHg-SHIELD-Block-", a);
        Assert.NotEqual(a, NistThreatGuardian.FirewallRuleName(@"C:\Temp\other.exe"));
    }

    [Fact]
    public void ThreatGuardian_AnalyzeHostsLines_handles_multi_host_and_ignores_loopback()
    {
        var hits = NistThreatGuardian.AnalyzeHostsLines(new[]
        {
            "# comment",
            "127.0.0.1 localhost",
            "::1 localhost",
            "0.0.0.0 telemetry.example",
            "198.51.100.10 update.microsoft.com store.steampowered.com # inline"
        });
        Assert.Equal(2, hits.Count);
        Assert.Contains(hits, h => h.Contains("update.microsoft.com"));
        Assert.Contains(hits, h => h.Contains("store.steampowered.com"));
    }

    [Fact]
    public void ThreatGuardian_IsRiskyPath_and_PublicIpv6_work_as_expected()
    {
        Assert.True(NistThreatGuardian.IsRiskyExecutionPath(@"C:\Users\Test\AppData\Roaming\drop.exe"));
        Assert.True(NistThreatGuardian.IsRiskyExecutionPath(@"C:\ProgramData\sketchy\run.exe"));
        Assert.False(NistThreatGuardian.IsRiskyExecutionPath(@"C:\Program Files\Steam\steam.exe"));

        Assert.True(NistThreatGuardian.IsPublicIpv6(new byte[] { 0x26, 0x06, 0x47, 0x00, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x11, 0x11 }));
        Assert.False(NistThreatGuardian.IsPublicIpv6(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1 }));
        Assert.False(NistThreatGuardian.IsPublicIpv6(new byte[] { 0xFE, 0x80, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1 }));
        Assert.False(NistThreatGuardian.IsPublicIpv6(new byte[] { 0xFD, 0x12, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1 }));
    }

    [Fact]
    public void SecurityAudit_RestoreAllCore_restores_guardian_keys_without_touching_sched()
    {
        var s = new AppSettings();
        s.TweakBackup["guardian.fw.tHg-SHIELD-Block-12345678"] = "tHg-SHIELD-Block-12345678";
        s.TweakBackup["guardian.proxy"] = "0|";
        s.TweakBackup["sched.PrioritySeparation"] = "2";
        var called = new List<string>();

        var failed = SecurityAudit.RestoreAllCore(s, (k, _) => { called.Add(k); return null; });
        Assert.Empty(failed);
        Assert.Equal(2, called.Count);
        Assert.False(s.TweakBackup.ContainsKey("guardian.proxy"));
        Assert.True(s.TweakBackup.ContainsKey("sched.PrioritySeparation"));
    }

    [Fact]
    public void GpuTelemetryBridge_reads_amd_lhm_metrics_and_populates_live_extras()
    {
        SensorRow Row(string hw, string name, LibreHardwareMonitor.Hardware.SensorType type, float val)
        {
            var r = new SensorRow
            {
                Hardware = hw,
                Name = name,
                Type = type,
                HardwareType = LibreHardwareMonitor.Hardware.HardwareType.GpuAmd
            };
            r.Update(val, val, val);
            return r;
        }

        var gpu = new GpuInfo { Name = "AMD Radeon RX 7800 XT", Vendor = "AMD", VramBytes = 16UL << 30 };
        var rows = new[]
        {
            Row("AMD Radeon RX 7800 XT", "GPU Core", LibreHardwareMonitor.Hardware.SensorType.Temperature, 68f),
            Row("AMD Radeon RX 7800 XT", "GPU Hot Spot", LibreHardwareMonitor.Hardware.SensorType.Temperature, 81f),
            Row("AMD Radeon RX 7800 XT", "GPU Core", LibreHardwareMonitor.Hardware.SensorType.Clock, 2480f),
            Row("AMD Radeon RX 7800 XT", "GPU Memory", LibreHardwareMonitor.Hardware.SensorType.Clock, 2438f),
            Row("AMD Radeon RX 7800 XT", "D3D 3D", LibreHardwareMonitor.Hardware.SensorType.Load, 96f),
            Row("AMD Radeon RX 7800 XT", "GPU Package", LibreHardwareMonitor.Hardware.SensorType.Power, 245f),
            Row("AMD Radeon RX 7800 XT", "D3D Dedicated Memory Used", LibreHardwareMonitor.Hardware.SensorType.SmallData, 7168f),
        };

        var snap = GpuTelemetryBridge.Read(rows, gpu, pollNvml: false);
        Assert.Equal(68f, snap.CoreTemp);
        Assert.Equal(81f, snap.HotspotTemp);
        Assert.Equal(2480u, snap.CoreClockMhz);
        Assert.Equal(96f, snap.LoadPercent);
        Assert.Equal(245f, snap.PowerWatts);
        Assert.Equal(7.0, snap.VramUsedGb!.Value, 2);

        var extras = gpu.LiveExtrasFromSnapshot(snap);
        Assert.Contains(extras, kv => kv.Key == "Clock GPU (ao vivo)" && kv.Value.Contains("2.480 MHz") || kv.Value.Contains("2,480 MHz") || kv.Value.Contains("2480"));
        Assert.Contains(extras, kv => kv.Key == "Hotspot");
    }

    [Fact]
    public void GpuCapabilities_and_SpecDb_cover_gtx16_rdna35_xe2lpg_and_laptop_models()
    {
        var gtx = GpuCapabilities.Detect("NVIDIA GeForce GTX 1660 Ti", "NVIDIA", "Turing", 6UL << 30);
        Assert.False(gtx.IsRtx);
        Assert.DoesNotContain("DLSS", gtx.RecommendedUpscaler, StringComparison.OrdinalIgnoreCase);

        var rdna35 = GpuCapabilities.Detect("AMD Radeon 890M Graphics", "AMD", null, 512UL << 20);
        Assert.False(rdna35.IsDiscrete);
        Assert.Equal("RDNA 3.5", rdna35.Arch);

        var xe2lpg = GpuCapabilities.Detect("Intel(R) Arc(TM) 140V GPU", "Intel", null, 512UL << 20);
        Assert.False(xe2lpg.IsDiscrete);
        Assert.Equal("Xe2-LPG", xe2lpg.Arch);

        var uhd = GpuCapabilities.Detect("Intel(R) UHD Graphics 770", "Intel", null, 0);
        Assert.False(uhd.SupportsRebar);

        var laptop4060 = GpuSpecDb.LookupByName("NVIDIA GeForce RTX 4060 Laptop GPU");
        Assert.NotNull(laptop4060);
        Assert.Equal("AD107M", laptop4060!.Chip);

        Assert.Equal(100, GameCatalog.GpuPerf("NVIDIA GeForce RTX 3090 Laptop GPU"));
        Assert.Equal(50, GameCatalog.GpuPerf("AMD Radeon RX 7600M"));
        Assert.Equal(20, GameCatalog.GpuPerf("Intel Arc A310"));
    }

    [Fact]
    public async Task DriverManager_and_MainWindow_handle_intel_and_amd_up_to_date()
    {
        var intel = new GpuDriverStatus { Vendor = "Intel", GpuName = "Intel Arc B580", Installed = "32.0.101.6647" };
        await DriverManager.CheckIntelAsync(intel, CancellationToken.None);
        Assert.Contains("intel.com", intel.OfficialPage, StringComparison.OrdinalIgnoreCase);

        var list = new List<GpuDriverStatus>
        {
            new() { Vendor = "AMD", DownloadUrl = "https://amd", Installed = "25.1", Latest = "25.1", GpuName = "up-to-date-amd" },
            new() { Vendor = "AMD", DownloadUrl = "https://amd", Installed = "32.0", Latest = "", GpuName = "unscanned-amd" },
            new() { Vendor = "AMD", DownloadUrl = "https://amd", Installed = "32.0", Latest = "25.1", GpuName = "wddm-amd" },
        };
        Assert.Equal(new[] { "wddm-amd" }, MainWindow.DriversToInstall(list).Select(g => g.GpuName));
    }

    [Fact]
    public void SoftwareKnowledgeDb_and_ConflictEngine_detect_expanded_rules()
    {
        Assert.NotNull(SoftwareKnowledgeDb.MatchProcess("L-Connect 3"));
        Assert.NotNull(SoftwareKnowledgeDb.MatchProcess("wallpaper64"));
        Assert.NotNull(SoftwareKnowledgeDb.MatchProcess("ProcessLasso"));
        Assert.NotNull(SoftwareKnowledgeDb.MatchProcess("Battle.net"));
        Assert.NotNull(SoftwareKnowledgeDb.MatchProcess("bdagent"));

        var conflicts = SoftwareConflictEngine.Analyze(
            new[] { "MSIAfterburner", "RadeonSoftware", "HWiNFO64", "SignalRgb", "FanControl" },
            gpuCaps: null,
            tHgRgbActive: true);

        Assert.Contains(conflicts, c => c.Id == "sw.rgb" && c.Severity == CheckLevel.Warn);
        Assert.Contains(conflicts, c => c.Id == "sw.gpuoc");
        Assert.Contains(conflicts, c => c.Id == "sw.superio");
        Assert.Contains(conflicts, c => c.Id == "sw.winring0");
    }

    [Fact]
    public void OcSetupAdvisor_and_SessionTimeline_guard_edge_cases()
    {
        Assert.Contains("Intel Arc", Core.Oc.OcSetupAdvisor.GpuAdvice("Intel Arc B580"));
        var durations = Core.Benchmark.SessionRecorder.ToDurations(new[] { 10.0, 9.5, 26.0 });
        Assert.Equal(0f, durations[0]);
        Assert.Equal(16.5f, durations[1], 2);

        var emptyMerged = Core.Benchmark.SessionRecorder.MergeFrames(new List<Core.Benchmark.SessionSample>(), Array.Empty<float>());
        Assert.Empty(emptyMerged);
    }
}
