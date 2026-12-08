using System.IO;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Intelligence;
using ThgOptimization.Core.Performance;

namespace ThgOptimization.Tests;

/// <summary>2.4: GAME BOOST por sessão, medição com PresentMon, alerta de piora depois de atualizar e navegação enxuta.</summary>
public class Release240Tests
{
    [Fact]
    public void Boost_session_takes_only_what_works_without_restart_and_is_safe()
    {
        var tweaks = new List<Tweak>
        {
            new() { Id = "power", Weight = 6, LaptopCaution = true },
            new() { Id = "gamedvr", Weight = 6 },
            new() { Id = "hags", Weight = 5, NeedsRestart = true },
            new() { Id = "coreparking", Weight = 1, Safety = TweakSafety.Moderate, AvoidFor = c => c.Contains("7950X3D") ? "X3D" : null },
            new() { Id = "placebo", Weight = 0 },
            new() { Id = "advanced", Weight = 3, Safety = TweakSafety.Advanced },
            new() { Id = "clean.copilot", Weight = 1 },
            new() { Id = "anticheat", Weight = 3, AntiCheatSafe = false },
        };

        var desktop = GameBoostSession.SelectSessionTweaks(tweaks, "AMD Ryzen 7 9800X3D", isLaptop: false).Select(t => t.Id);
        Assert.Equal(new[] { "power", "gamedvr", "coreparking" }, desktop);

        var laptop = GameBoostSession.SelectSessionTweaks(tweaks, "AMD Ryzen 7 9800X3D", isLaptop: true).Select(t => t.Id);
        Assert.Equal(new[] { "gamedvr", "coreparking" }, laptop);

        var dualX3d = GameBoostSession.SelectSessionTweaks(tweaks, "AMD Ryzen 9 7950X3D", isLaptop: false).Select(t => t.Id);
        Assert.Equal(new[] { "power", "gamedvr" }, dualX3d);

        // O que exige reiniciar não entra na sessão (nunca chegaria a valer), mas é contado como pendente no TURBO.
        Assert.True(GameBoostSession.IsRestartTweak(tweaks[2], "x", isLaptop: false));
    }

    [Fact]
    public void Boost_session_list_survives_snapshot_and_null_migration()
    {
        var s = new AppSettings();
        s.BoostSessionTweaks.Add("power");
        s.BoostGpuPrefExes.Add(@"C:\Jogos\jogo.exe");
        var copy = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(s.SerializeSnapshot())!;
        Assert.Equal(new[] { "power" }, copy.BoostSessionTweaks);
        Assert.Equal(new[] { @"C:\Jogos\jogo.exe" }, copy.BoostGpuPrefExes);
        Assert.False(copy.BoostKeepAfterExit); // padrão: fechar o tHg devolve o Windows ao que era
        Assert.True(copy.BoostLightAgent);
    }

    [Fact]
    public void Real_tweaks_in_the_boost_session_never_need_restart_and_skip_cleanup()
    {
        foreach (var t in GameBoostSession.SelectSessionTweaks(WindowsTweaks.Definitions(), "Intel Core i5-12400F", isLaptop: false))
        {
            Assert.False(t.NeedsRestart, t.Id);
            Assert.False(t.Id.StartsWith("clean.", StringComparison.Ordinal), t.Id);
            Assert.True(t.Weight > 0, t.Id);
        }
    }

    private const string Header =
        "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,CPUStartTime," +
        "MsCPUBusy,MsCPUWait,MsGPULatency,MsGPUTime,MsGPUBusy,MsGPUWait,DisplayLatency,DisplayedTime,MsAnimationError,AnimationTime," +
        "MsClickToPhotonLatency,MsAllInputToPhotonLatency,InstrumentedLatency,MsBetweenPresents,MsInPresentAPI,MsBetweenDisplayChange," +
        "MsUntilDisplayed,MsRenderPresentLatency,MsBetweenSimulationStart,MsPCLatency,MsBetweenAppStart";

    private static string Row(double ft, double gpuBusy, string runtime = "Vulkan", string anim = "0.2") => FormattableString.Invariant(
        $"game.exe,4242,0x1,{runtime},0,0,1,Hardware: Independent Flip,1.0,{ft * 0.5:0.###},{ft * 0.5:0.###},1.0,{gpuBusy:0.###},{gpuBusy:0.###},0.1,{12.5},{ft:0.###},{anim},1.0,NA,NA,NA,{ft:0.###},0.2,{ft:0.###},5.0,6.0,{ft:0.###},NA,{ft:0.###}");

    [Fact]
    public void PresentMon_parser_reads_columns_by_name_and_tolerates_NA()
    {
        var p = PresentMonCsvParser.FromHeader(Header)!;
        Assert.NotNull(p);
        Assert.True(p.TryParse(Row(10, 9.5), out var f, out int pid));
        Assert.Equal(4242, pid);
        Assert.Equal(10, f.MsBetweenPresents, 3);
        Assert.Equal(9.5, f.MsGpuBusy!.Value, 3);
        Assert.Null(f.MsPcLatency); // "NA"
        Assert.Equal("Vulkan", f.Runtime);
        Assert.Equal("Hardware: Independent Flip", f.PresentMode);
        Assert.Null(PresentMonCsvParser.FromHeader("Application,ProcessID")); // sem frametime não é cabeçalho útil
        Assert.False(p.TryParse("game.exe,1,2", out _, out _));
    }

    [Theory]
    [InlineData(9.6, PresentMonLimit.Gpu)]
    [InlineData(4.0, PresentMonLimit.Cpu)]
    [InlineData(7.5, PresentMonLimit.Balanced)]
    public void PresentMon_summary_measures_the_bottleneck_from_gpu_busy(double gpuBusy, PresentMonLimit expected)
    {
        var p = PresentMonCsvParser.FromHeader(Header)!;
        var frames = new List<PresentMonFrame>();
        for (int i = 0; i < 200; i++)
        {
            Assert.True(p.TryParse(Row(10, gpuBusy), out var f, out _));
            frames.Add(f);
        }
        var s = PresentMonSummary.From(frames, "game.exe")!;
        Assert.Equal(expected, s.Limit);
        Assert.Equal(100, s.AvgFps, 1);
        Assert.Equal(100, s.DisplayedFps!.Value, 1);
        Assert.Equal("Vulkan", s.Runtime);
        Assert.Equal(12.5, s.AvgDisplayLatencyMs!.Value, 3);
        Assert.False(string.IsNullOrWhiteSpace(s.Verdict));
    }

    [Fact]
    public void PresentMon_summary_needs_enough_frames_and_reports_one_percent_low()
    {
        var p = PresentMonCsvParser.FromHeader(Header)!;
        var frames = new List<PresentMonFrame>();
        for (int i = 0; i < 98; i++) { p.TryParse(Row(10, 9), out var f, out _); frames.Add(f); }
        p.TryParse(Row(40, 9), out var spike, out _);
        frames.Add(spike);
        frames.Add(spike);
        var s = PresentMonSummary.From(frames, "game.exe")!;
        Assert.Equal(25, s.Low1Fps, 1); // percentil 99 do frametime: cai nos frames de 40 ms
        Assert.Null(PresentMonSummary.From(frames.Take(5).ToList(), "game.exe"));
    }

    private static GameSessionRecord Session(int daysAgo, double low1, double avg, string driver, string os = "26300.1") =>
        new(new DateTime(2026, 12, 8).AddDays(-daysAgo), "Cyberpunk 2077", 30, avg, low1, false, Driver: driver, Os: os);

    [Fact]
    public void Update_regression_warns_once_after_two_sessions_on_the_new_driver()
    {
        var old1 = Session(10, 80, 120, "32.0.15.6000");
        var old2 = Session(8, 82, 121, "32.0.15.6000");
        var new1 = Session(2, 60, 110, "32.0.15.7000");
        var new2 = Session(1, 62, 111, "32.0.15.7000");

        // Uma sessão no driver novo ainda não basta.
        Assert.Null(UpdateRegression.Check(new[] { new1, old2, old1 }, new1));

        var f = UpdateRegression.Check(new[] { new2, new1, old2, old1 }, new2)!;
        Assert.True(f.Worse);
        Assert.Contains("32.0.15.6000 → 32.0.15.7000", f.Text);
        Assert.True(f.Low1Change < -0.2);

        // Terceira sessão no driver novo: já avisou, não repete.
        var new3 = Session(0, 61, 110, "32.0.15.7000");
        Assert.Null(UpdateRegression.Check(new[] { new3, new2, new1, old2, old1 }, new3));
    }

    [Fact]
    public void Update_regression_ignores_noise_and_credits_improvements()
    {
        var old1 = Session(10, 80, 120, "A");
        var old2 = Session(8, 82, 121, "A");
        var noisy = new[] { Session(1, 79, 119, "B"), Session(2, 78, 120, "B"), old2, old1 };
        Assert.Null(UpdateRegression.Check(noisy, noisy[0]));

        var better = new[] { Session(1, 95, 125, "B"), Session(2, 94, 124, "B"), old2, old1 };
        var f = UpdateRegression.Check(better, better[0])!;
        Assert.False(f.Worse);
        Assert.Contains("melhorou", f.Title);
    }

    [Fact]
    public void Update_regression_names_the_windows_build_when_the_driver_did_not_change()
    {
        var list = new[]
        {
            Session(1, 60, 100, "A", "26300.2"), Session(2, 61, 100, "A", "26300.2"),
            Session(8, 80, 120, "A", "26300.1"), Session(10, 81, 121, "A", "26300.1"),
        };
        var f = UpdateRegression.Check(list, list[0])!;
        Assert.Contains("Windows build 26300.1 → 26300.2", f.Text);
    }

    [Fact]
    public void Navigation_has_seven_areas_and_keeps_every_page()
    {
        string areas = File.ReadAllText(Path.Combine(RepoText.Root, "MainWindow.Areas.cs"));
        int count = System.Text.RegularExpressions.Regex.Matches(areas, @"^\s+new\(""\w+"", ""[^""]+"", ""[^""]*"", new\[\]", System.Text.RegularExpressions.RegexOptions.Multiline).Count;
        Assert.Equal(7, count);
        string xaml = File.ReadAllText(Path.Combine(RepoText.Root, "MainWindow.xaml"));
        // Toda página de navegação continua com aba em alguma área.
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(xaml, @"<ScrollViewer x:Name=""(Page\w+)"""))
            if (xaml.Contains($"Tag=\"{m.Groups[1].Value}\""))
                Assert.Contains($"new AreaTab(\"{m.Groups[1].Value}\"", areas);
    }
}
