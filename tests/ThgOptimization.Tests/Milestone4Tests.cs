using System.Buffers.Binary;
using LibreHardwareMonitor.Hardware;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Hardware;
using ThgOptimization.Core.Intelligence;

namespace ThgOptimization.Tests;

public sealed class Milestone4Tests
{
    [Fact]
    public void SensorRow_caches_formatted_strings_and_fires_property_changed()
    {
        var row = new SensorRow { Name = "GPU Core", Type = SensorType.Temperature, HardwareType = HardwareType.GpuNvidia };
        int fires = 0;
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SensorRow.Value)) fires++; };

        row.Update(65.5f, 40.0f, 70.0f);
        Assert.Contains("65", row.Value);
        Assert.Same(row.Value, row.Value);
        Assert.Equal(1, fires);

        row.Update(65.5f, 40.0f, 70.0f);
        Assert.Equal(1, fires);

        row.Update(null, 40.0f, 70.0f, unavailable: true);
        Assert.Equal(SensorRow.UnavailableText, row.Value);
    }

    [Fact]
    public void SensorMonitor_SelectGpuCoreTemperature_prefers_core_over_hotspot()
    {
        var t = SensorMonitor.SelectGpuCoreTemperature(new (string, float)[]
        {
            ("GPU Hot Spot", 92f),
            ("GPU Core", 68f),
        });
        Assert.Equal(68f, t);
    }

    [Fact]
    public void FanCurves_ParseCustom_enforces_monotonic_non_decreasing_duty()
    {
        var pts = FanCurves.ParseCustom("30:50, 50:30, 70:85");
        Assert.Equal(3, pts.Count);
        Assert.True(pts[1].P >= pts[0].P);
        Assert.True(pts[2].P >= pts[1].P);
    }

    [Fact]
    public void FanCurves_Step_max_source_falls_back_when_one_sensor_drops()
    {
        var cfg = new FanChannelSettings { Preset = "balanced", Source = "max" };
        bool setCalled = false;
        float setVal = 0;
        var outp = new FanOutput("f1", "chip", "SysFan1", v => { setCalled = true; setVal = v; }, () => { }, () => "1200 RPM");
        var view = new FanChannelView(outp, cfg);

        string live = FanCurves.Step(view, new FanSettings(), cpu: 50f, gpu: null, dt: 1.0);
        Assert.True(setCalled);
        Assert.InRange(setVal, 35f, 45f);
        Assert.Contains("40", live);
    }

    [Fact]
    public void GpuCapabilities_Blackwell_has_no_hotspot_and_Rdna1_has_rebar()
    {
        var blackwell = GpuCapabilities.Detect("NVIDIA GeForce RTX 5080", "NVIDIA", "Blackwell", 16UL << 30);
        Assert.False(blackwell.HasHotspot);

        var rdna1 = GpuCapabilities.Detect("AMD Radeon RX 5700 XT", "AMD", "RDNA 1", 8UL << 30);
        Assert.True(rdna1.SupportsRebar);
    }

    [Fact]
    public void GpuSpecDb_knows_StrixHalo_and_ArrowLake()
    {
        var strix = GpuSpecDb.Find("1002", "1586", "AMD Radeon 8060S");
        Assert.NotNull(strix);
        Assert.Equal("RDNA 3.5", strix!.Arch);

        var arl = GpuSpecDb.Find("8086", "7D67", "Intel Graphics");
        Assert.NotNull(arl);
        Assert.Equal("Xe-LPG", arl!.Arch);
    }

    [Fact]
    public void DiskHealth_ParseNvmeHealthLog_decodes_page_02_fields()
    {
        byte[] page = new byte[512];
        page[0] = 0x02; // Critical warning
        BinaryPrimitives.WriteUInt16LittleEndian(page.AsSpan(1, 2), 315); // 315 K = 41.85 -> 41.9 C
        page[3] = 99; // Available spare
        page[5] = 4;  // Percentage used
        BinaryPrimitives.WriteUInt128LittleEndian(page.AsSpan(32, 16), 2_000_000); // ~1024 GB read
        BinaryPrimitives.WriteUInt128LittleEndian(page.AsSpan(48, 16), 1_000_000); // ~512 GB written
        BinaryPrimitives.WriteUInt128LittleEndian(page.AsSpan(128, 16), 450);      // hours
        BinaryPrimitives.WriteUInt128LittleEndian(page.AsSpan(144, 16), 3);        // unsafe shutdowns
        BinaryPrimitives.WriteUInt128LittleEndian(page.AsSpan(160, 16), 1);        // media errors

        var parsed = DiskHealth.ParseNvmeHealthLog(page);
        Assert.NotNull(parsed);
        Assert.Equal(0x02, parsed!.CriticalWarning);
        Assert.InRange(parsed.CompositeTempC!.Value, 41.5, 42.2);
        Assert.Equal(4, parsed.PercentageUsed);
        Assert.Equal(450, parsed.PowerOnHours);
        Assert.Equal(3, parsed.UnsafeShutdowns);
        Assert.Equal(1, parsed.MediaErrors);
        Assert.InRange(parsed.WrittenGb, 511.9, 512.1);
    }

    [Fact]
    public void PresentMonCsvParser_parses_with_span_zero_split()
    {
        var parser = PresentMonCsvParser.FromHeader("Application,ProcessID,PresentRuntime,PresentMode,MsBetweenPresents,MsGPUBusy,MsCPUBusy,DisplayLatency");
        Assert.NotNull(parser);
        bool ok = parser!.TryParse("cs2.exe,1234,DXGI,Hardware: Independent Flip,4.0,3.2,2.1,6.5", out var f, out int pid);
        Assert.True(ok);
        Assert.Equal(1234, pid);
        Assert.Equal(4.0, f.MsBetweenPresents, 2);
        Assert.Equal(3.2, f.MsGpuBusy!.Value, 2);
        Assert.Equal("cs2.exe", parser.Application("cs2.exe,1234,DXGI,Hardware: Independent Flip,4.0,3.2,2.1,6.5"));
    }

    [Fact]
    public void ExperimentEvaluator_requires_at_least_5_runs()
    {
        Assert.Equal(5, ExperimentEvaluator.MinRuns);
    }

    [Fact]
    public void LatencyTest_explains_mountmgr()
    {
        var (what, _) = LatencyTest.Explain("mountmgr.sys");
        Assert.Contains("Disco", what);
    }

    [Fact]
    public void DduOptions_defaults_to_Monitors_false_and_preserves_cuda()
    {
        var opt = new DduOptions(true, false, true, true);
        Assert.False(opt.Monitors);
        Assert.True(DduCleaner.IsPreservedNvidiaSubdir("CUDA"));
        Assert.True(DduCleaner.IsPreservedNvidiaSubdir("NVIDIA Broadcast"));
        Assert.True(DduCleaner.IsPreservedNvidiaSubdir("PhysX"));
        Assert.False(DduCleaner.IsPreservedNvidiaSubdir("Display.Driver"));
    }

    [Fact]
    public void Bottleneck_prealloc_vram_at_low_gpu_load_is_not_flagged_as_vram_bottleneck()
    {
        var s = new LoadSample(GpuLoad: 40f, CpuTotal: 30f, CpuMaxCore: 40f, BusiestCore: null,
                               VramPct: 97.5, RamPct: 50f, GpuTemp: 55f, CpuTemp: 55f, GpuThermalCap: false, Fps: 140);
        Assert.Equal(Limiter.Capped, s.Classify());
    }

    [Fact]
    public void RgbEngine_Hsv_and_TempColor_produce_valid_rgb()
    {
        var cool = RgbEngine.TempColor(35f);
        var hot = RgbEngine.TempColor(90f);
        Assert.True(hot.R > cool.R);
        Assert.Equal((255, 0, 0), RgbEngine.HsvToRgb(0.0, 1.0, 1.0));
    }
}
