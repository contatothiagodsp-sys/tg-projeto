using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Hardware;
using ThgOptimization.Core.Oc;
using ThgOptimization.Core.Performance;
using ThgOptimization.Core.Security;
using ThgOptimization.Core.Software;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

[Collection("FanControlGlobal")]
public class Release300Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "thg-r300-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        GameIconCache.Clear();
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    [Theory]
    [InlineData("Intel(R) Arc(TM) B580 Graphics", "Intel", 128)]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", "Intel", 128)]
    public void GpuCapabilities_arc_uses_128_cores_per_xecore(string name, string vendor, int expectedCores)
    {
        var caps = GpuCapabilities.Detect(name, vendor, null, 12UL << 30);
        Assert.Equal(expectedCores, caps.CoresPerUnit);
    }

    [Fact]
    public void OverlayMetrics_NeedsVram_includes_vram_pct()
    {
        Assert.True(OverlayMetrics.NeedsVram(new HashSet<string> { "vram_pct" }));
        Assert.True(OverlayMetrics.NeedsVram(new HashSet<string> { "vram_used" }));
        Assert.False(OverlayMetrics.NeedsVram(new HashSet<string> { "fps" }));
    }

    [Fact]
    public void SensorRow_does_not_spam_notifications_for_repeated_NaN()
    {
        var row = new SensorRow { Id = "t", Name = "Temp", Type = LibreHardwareMonitor.Hardware.SensorType.Temperature };
        int changes = 0;
        row.PropertyChanged += (_, _) => changes++;
        row.Update(float.NaN, float.NaN, float.NaN);
        int afterFirst = changes;
        row.Update(float.NaN, float.NaN, float.NaN);
        Assert.Equal(afterFirst, changes);
    }

    [Fact]
    public void FrameTimeStatistics_StudentTP_computes_welch_p_value_under_alpha()
    {
        double p = FrameTimeStatistics.StudentTP(
            new[] { 100.0, 102.0, 99.0, 101.0, 100.5, 99.5, 101.0, 100.0, 100.2, 99.8, 100.4, 100.6, 100.1, 99.9, 100.3 },
            new[] { 120.0, 121.0, 119.0, 122.0, 120.5, 119.5, 121.0, 120.0, 120.2, 119.8, 120.4, 120.6, 120.1, 119.9, 120.3 });
        Assert.True(p < FrameTimeStatistics.Alpha);
    }

    [Fact]
    public void ReferenceBenchmarks_does_not_match_desktop_key_for_laptop_gpu()
    {
        var keys = new[] { "RTX 4070", "RX 9070 XT" };
        Assert.Null(ReferenceBenchmarks.MatchKey(keys, "NVIDIA GeForce RTX 4070 Laptop GPU"));
        Assert.Null(ReferenceBenchmarks.MatchKey(keys, "NVIDIA GeForce RTX 4070 Max-Q"));
        Assert.Equal("RTX 4070", ReferenceBenchmarks.MatchKey(keys, "NVIDIA GeForce RTX 4070"));
    }

    [Fact]
    public void FanCurves_resets_hysteresis_peak_after_ramp_down()
    {
        var v = new FanChannelView(
            new FanOutput("f1", "chip", "Case", _ => { }, () => { }, () => "1000 RPM"),
            new FanChannelSettings { Preset = "custom", Source = "cpu", Custom = "30:30, 80:80" });
        var g = new FanSettings { HysteresisC = 3, EmaSeconds = 0.1, FallDelayS = 1, RiseRate = 100, FallRate = 100 };

        FanCurves.Step(v, g, 80f, null, dt: 1.0); // sobe para ~80% e fixa PeakT ~80
        Assert.True(v.PeakT > 70);
        FanCurves.Step(v, g, 30f, null, dt: 2.0); // resfria -> rampa para ~30% e renova PeakT
        Assert.True(v.PeakT < 50);
    }

    [Fact]
    public void FanControlEngine_does_not_wait_double_delay_on_stale_sensor()
    {
        long now = 1;
        var current = new FanInputs(50, null);
        var duties = new List<float>();
        int restores = 0;
        var engine = new FanControlEngine((_, _, _) => current, () => new FanSettings(), () => false) { Clock = () => now };
        engine.SetChannels(new[]
        {
            new FanChannelView(new FanOutput("id", "chip", "CPU Fan", duties.Add, () => restores++, () => "1000 RPM"),
                new FanChannelSettings { Preset = "custom", Source = "cpu", Custom = "30:20, 70:80" }),
        });

        engine.Step(); // t=0: leitura boa
        current = new FanInputs(null, null); // leitura perdida, cache segura por HoldLastValid
        now += 10 * System.Diagnostics.Stopwatch.Frequency;
        engine.Step();
        Assert.False(engine.SensorUnavailable);
        Assert.DoesNotContain(100f, duties); // não dispara 100% durante o HoldLastValid

        now += 6 * System.Diagnostics.Stopwatch.Frequency; // t=16s > SensorFailsafeAfter(15s) sem esperar 15s+15s=30s
        engine.Step();
        Assert.True(engine.SensorUnavailable);
        Assert.Equal(1, restores);
    }

    [Fact]
    public void FanControlEngine_EmergencyReleaseAll_releases_active_outputs()
    {
        int restores = 0;
        var engine = new FanControlEngine((_, _, _) => new FanInputs(50, 50), () => new FanSettings(), () => false);
        engine.SetChannels(new[]
        {
            new FanChannelView(new FanOutput("id", "chip", "Case", _ => { }, () => restores++, () => "1000 RPM"),
                new FanChannelSettings { Preset = "balanced", Source = "cpu" }),
        });
        FanControlEngine.EmergencyReleaseAll();
        Assert.True(restores >= 1);
    }

    private sealed class FailingFirstApplyProvider : OverclockProviderBase
    {
        private int _val = 50;
        public FailingFirstApplyProvider() : base(isSimulated: true) { }
        public override OcVendor Vendor => OcVendor.NvidiaGpu;
        public override OcTelemetry ReadTelemetry() => new(50, null);
        protected override int? ReadValue() => _val;
        protected override string? WriteValue(int value)
        {
            if (value == 100) return "falha simulada";
            _val = value;
            return null;
        }
    }

    [Fact]
    public void OverclockProviderBase_clears_baseline_when_initial_failed_apply_undoes_cleanly()
    {
        var p = new FailingFirstApplyProvider();
        var failed = p.Apply(new OcRequest(OcVendor.NvidiaGpu, 100));
        Assert.Equal(OcStatus.Failed, failed.Status);
        var restored = p.Restore();
        Assert.Contains("Nenhum ajuste feito", restored.Message);
    }

    [Theory]
    [InlineData("Intel(R) Core(TM) i5-1035G1", 10)]
    [InlineData("Intel(R) Core(TM) i7-1065G7", 10)]
    [InlineData("Intel(R) Core(TM) i7-8700K", 8)]
    [InlineData("Intel(R) Core(TM) i5-13600K", 13)]
    public void CpuTier_parses_intel_4digit_10th_gen_mobile_correctly(string cpu, int expectedGen)
    {
        Assert.Equal(expectedGen, CpuTier.IntelGeneration(cpu));
    }

    [Fact]
    public void CpuTier_treats_ryzen_ai_300_as_modern()
    {
        Assert.False(CpuTier.LacksMbec("AMD Ryzen AI 9 HX 370 w/ Radeon 890M"));
        Assert.False(CpuTier.IsOld("AMD Ryzen AI 7 350"));
    }

    [Theory]
    [InlineData("MSI", "MAG B650M MORTAR WIFI", true)]
    [InlineData("Micro-Star International Co., Ltd.", "MPG B650I EDGE WIFI", true)]
    [InlineData("MSI", "MAG B850M MORTAR", true)]
    [InlineData("MSI", "MPG B550 GAMING PLUS", false)]
    public void MsiSecurityAdvisor_matches_am5_matx_and_itx_boards(string maker, string model, bool expected)
    {
        Assert.Equal(expected, MsiSecurityAdvisor.Applies(maker, model));
    }

    [Fact]
    public void MeasurementFlow_holds_before_reboot_when_boot_timestamp_unchanged()
    {
        var boot = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
        var pending = new PendingMeasurement { Kind = "hags", StateAtStart = false, StartedAtBootUtc = boot };
        Assert.Equal(MeasurementStep.RemindOnce, MeasurementFlow.Decide(pending, stateNow: true, currentBootUtc: boot.AddSeconds(2)));
        Assert.Equal(MeasurementStep.RunBenchmark, MeasurementFlow.Decide(pending, stateNow: true, currentBootUtc: boot.AddMinutes(3)));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\run.exe\" --arg value.exe", @"C:\Program Files\App\run.exe")]
    [InlineData(@"C:\Tools\helper.exe --host=evil.exe", @"C:\Tools\helper.exe")]
    public void StartupManager_ExeFromCommand_parses_exe_boundary(string cmd, string expected)
    {
        Assert.Equal(expected, StartupManager.ExeFromCommand(cmd));
    }

    [Fact]
    public void SchedulerTweak_W32Target_is_0x26()
    {
        Assert.Equal(0x26, SchedulerTweak.W32Target);
    }

    [Fact]
    public void WindowsTweaks_contains_new_v3_tweaks_without_duplicate_ids()
    {
        var defs = WindowsTweaks.Definitions();
        Assert.Contains(defs, t => t.Id == "nvmepm");
        Assert.Contains(defs, t => t.Id == "autohdr");
        Assert.Equal(defs.Count, defs.Select(t => t.Id).Distinct().Count());
    }

    [Fact]
    public void CryptoVault_authenticates_header_flags_and_preserves_unreadable_vault_key()
    {
        using var vault = CryptoVault.ForDirectory(_dir, "S-1-5-21-R300");
        byte[] blob = vault.EncryptBytes(Encoding.UTF8.GetBytes("{\"x\":1}"), VaultPurpose.Settings, "test.json");
        blob[5] = 0; // manipula byte de flags no cabeçalho
        Assert.ThrowsAny<CryptographicException>(() => vault.DecryptBytes(blob, VaultPurpose.Settings, "test.json"));

        string keyDir = Path.Combine(_dir, "preserve-key");
        Directory.CreateDirectory(keyDir);
        byte[] bogusKey = { 1, 2, 3, 4, 5 };
        string keyPath = Path.Combine(keyDir, "vault.key");
        File.WriteAllBytes(keyPath, bogusKey);
        using var vault2 = CryptoVault.ForDirectory(keyDir, "S-1-5-21-R300");
        Assert.ThrowsAny<CryptographicException>(() => vault2.EncryptBytes(Encoding.UTF8.GetBytes("hi"), VaultPurpose.Settings, "a.json"));
        Assert.Equal(bogusKey, File.ReadAllBytes(keyPath));
    }

    [Theory]
    [InlineData(unchecked((int)0x80092013), SignatureState.Unverifiable)] // CRYPT_E_REVOCATION_OFFLINE
    [InlineData(unchecked((int)0x80092012), SignatureState.Unverifiable)] // CRYPT_E_NO_REVOCATION_CHECK
    [InlineData(unchecked((int)0x800B010E), SignatureState.Unverifiable)] // CERT_E_REVOCATION_FAILURE
    [InlineData(unchecked((int)0x800B010C), SignatureState.Invalid)]      // CERT_E_REVOKED
    public void BinaryTrust_Classify_separates_offline_revocation_from_revoked(int code, SignatureState expected)
    {
        Assert.Equal(expected, BinaryTrust.Classify(code));
    }

    [Theory]
    [InlineData("0:0:0:0:0:ffff:127.0.0.1", false)]
    [InlineData("0:0:0:0:0:ffff:192.168.1.50", false)]
    [InlineData("0:0:0:0:0:ffff:8.8.8.8", true)]
    public void NistThreatGuardian_IsPublicIpv6_handles_ipv4_mapped_addresses(string ipText, bool expected)
    {
        Assert.Equal(expected, NistThreatGuardian.IsPublicIpv6(IPAddress.Parse(ipText).GetAddressBytes()));
    }

    [Theory]
    [InlineData("NVDisplay.Container")]
    [InlineData("atiesrxx")]
    [InlineData("igfxEM")]
    public void SoftwareKnowledgeDb_does_not_mark_base_driver_services_as_overlays(string proc)
    {
        Assert.False(SoftwareKnowledgeDb.HasFlag(proc, SoftwareFlags.HasOverlay));
        Assert.False(SoftwareKnowledgeDb.HasFlag(proc, SoftwareFlags.CapturesVideo));
        Assert.True(SoftwareKnowledgeDb.IsNeverKill(proc));
    }

    [Fact]
    public void GameIconCache_bounds_entries_by_MaxEntries()
    {
        GameIconCache.Clear();
        for (int i = 0; i < GameIconCache.MaxEntries + 40; i++)
            _ = GameIconCache.Get(Path.Combine(_dir, $"fake-game-{i}.exe"));
        Assert.InRange(GameIconCache.Count, 1, GameIconCache.MaxEntries);
        GameIconCache.Clear();
        Assert.Equal(0, GameIconCache.Count);
    }

    [Fact]
    public void MemoryBench_MeasureBandwidth_simd_runs_cleanly_or_respects_cancel()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var (read, copy) = MemoryBench.MeasureBandwidth(cts.Token);
        Assert.Equal(0, read);
        Assert.Equal(0, copy);
    }
}
