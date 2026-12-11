using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ThgOptimization.Infrastructure;
using ThgOptimization.Services;
using ThgOptimization.ViewModels;

namespace ThgOptimization.Views.Pages;

/// <summary>Página Jogos: as abas e a linha do tempo de FPS. O resto mora nos ViewModels.</summary>
public partial class GamesPage : UserControl, ILazyPage
{
    private readonly AppSessionContext? _ctx;

    public GamesPage() => InitializeComponent();

    private readonly GameLabViewModel? _lab;
    private readonly GameLaunchViewModel? _launch;
    internal GameLabViewModel? Lab => _lab;
    internal GameLaunchViewModel? Launch => _launch;
    internal GamesViewModel? Games { get; }

    public GamesPage(AppSessionContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
        _lab = new GameLabViewModel(ctx.Settings, ctx.Settings.Save, LabServices(ctx));
        _launch = new GameLaunchViewModel(ctx.Settings, ctx.Settings.Save);
        Games = new GamesViewModel(GamesFor(ctx, _launch));
        Games.GameSelected += () => PageScroll.Offset = Vector.Zero;
        DataContext = Games;
        PanelPresentMon.DataContext = _lab;
        LaunchCard.DataContext = _launch;
        _comp = new CompetitiveViewModel(CompetitiveFor(ctx));
        PanelComp.DataContext = _comp;
        OnActivated();
    }

    private readonly CompetitiveViewModel? _comp;
    private bool _compLoaded;
    internal CompetitiveViewModel? Comp => _comp;

    internal static GamesServices GamesFor(AppSessionContext ctx, GameLaunchViewModel launch) => new(
        () =>
        {
            var s = ctx.Settings;
            return s.Read(x => new GameOptions(x.BoostKeepAfterExit, x.BoostLightAgent, x.GameModePowerPlan, x.GameModeCleanRam,
                x.GameModeProBalance, x.GameModeEcoQos, x.GameModeQuiet, x.GameModeMaxRefresh, x.GameModeTimer,
                string.Equals(x.OverlayLayout, "bar", StringComparison.OrdinalIgnoreCase)));
        },
        o =>
        {
            var s = ctx.Settings;
            s.Mutate(() =>
            {
                s.BoostKeepAfterExit = o.KeepBoost;
                s.BoostLightAgent = o.LightAgent;
                s.GameModePowerPlan = o.PowerPlan;
                s.GameModeCleanRam = o.CleanRam;
                s.GameModeProBalance = o.ProBalance;
                s.GameModeEcoQos = o.EcoQos;
                s.GameModeQuiet = o.Quiet;
                s.GameModeMaxRefresh = o.MaxHz;
                s.GameModeTimer = o.Timer;
                s.OverlayLayout = o.BarOverlay ? "bar" : "card";
            });
            s.RequestSave();
        },
        () => ctx.BoostActive,
        ctx.ToggleBoostAsync,
        () => ctx.GameMode is { Active: true, ActiveGameName: { } gn } ? gn : null,
        () => ctx.OverlayActive,
        ctx.ToggleOverlay,
        force => GameLibrary.ScanCached(ctx.Settings.CopyList(x => x.CustomGames), force),
        launch.Select,
        () => ctx.Intelligence?.Store.Read(d => d.Games.Values
            .Where(g => g.History.Count > 0)
            .OrderByDescending(g => g.LastPlayed ?? DateTime.MinValue)
            .Take(8)
            .Select(g => Core.Intelligence.GameTrend.Of(g.Name, g.History))
            .ToList()),
        () => ctx.Intelligence?.Store.Read(d => d.History.Take(15).ToList()),
        () =>
        {
            if (ctx.Intelligence?.LastAnalysis is not { } a) return null;
            return Core.Intelligence.IntelligenceHtmlReport.Save(a.Report, Core.Intelligence.SessionHealthScore.Evaluate(a.Report), a.Learning, a.Recommendations, ctx.Intelligence.Machine);
        },
        path => Unelevated.OpenInShell(path).Process?.Dispose());

    internal static CompetitiveServices CompetitiveFor(AppSessionContext ctx) => new(
        CompetitiveProfiles.IsPrepared,
        () => CompetitiveProfiles.Prepare(ctx.Settings),
        () => CompetitiveProfiles.RestoreAll(ctx.Settings),
        NvDriverProfiles.Init,
        () => NvDriverProfiles.DetectInstalled(GameLibrary.ScanCached(ctx.Settings.CopyList(s => s.CustomGames))).ToList(),
        () =>
        {
            var displays = DisplayTuner.List();
            var main = displays.FirstOrDefault(d => d.Primary) ?? displays.FirstOrDefault();
            return (VrrDetector.IsVrrSupported(displays), main?.CurrentHz ?? 60);
        },
        NvDriverProfiles.AreApplied,
        (p, vrr, hz) => NvDriverProfiles.Apply(p, vrr, hz, ctx.Settings),
        () => NvDriverProfiles.RestoreAll(ctx.Settings),
        () => SensorMonitor.IsElevated);

    internal static GameLabServices LabServices(AppSessionContext ctx) => new(
        Game: () => ctx.GameMode is { Active: true, ActiveGamePid: int pid } gm ? new ActiveGame(pid, gm.ActiveGameName ?? "jogo") : null,
        Sample: () => BottleneckAnalyzer.Sample(ctx.Monitor, MainGpu(ctx), ctx.Frames.GetForegroundStats()),
        Capture: (pid, duration, onFrames, frames, ct) => PresentMonTool.CaptureAsync(pid, duration, onFrames, ct, frames),
        Captured: s => ctx.LastCapture = s,
        Open: path => Unelevated.OpenInShell(path).Process?.Dispose());

    /// <summary>A placa dedicada primeiro: é ela que o jogo usa.</summary>
    private static GpuInfo? MainGpu(AppSessionContext ctx) =>
        ctx.Gpus.FirstOrDefault(g => g.Vendor is "NVIDIA" or "AMD" && !g.Name.Contains("Graphics", StringComparison.OrdinalIgnoreCase)) ?? ctx.Gpus.FirstOrDefault();

    public void OnActivated()
    {
        if (_ctx == null || Games == null) return;
        Games.LoadOptions();
        RefreshBoostVisual();
        _ = Games.LoadLibraryAsync();
        Games.RefreshIntel();
        if (_ctx.LastCapture is { } last && _lab != null)
        {
            _lab.ResultText = DescribeCapture(last);
            _lab.LatencyText = Core.Benchmark.GameLab.LatencyText(last);
        }
    }

    internal static string DescribeCapture(Core.Benchmark.PresentMonSummary s) =>
        $"{s.Application} ({s.Runtime}) · {s.AvgFps:0.0} FPS médios · 1% low {s.Low1Fps:0.0} FPS · Latência tela: {s.AvgDisplayLatencyMs:0.0} ms\nVeredito: {s.Verdict}";

    public void OnTick()
    {
        RefreshBoostVisual();
        _lab?.Tick();
    }

    internal void RefreshBoostVisual()
    {
        if (_ctx == null) return;
        Games?.RefreshBoost();
        if (_ctx.Frames.GetForegroundStats() is { } fg && fg.RecentFrameTimes.Length > 1)
        {
            var pts = fg.RecentFrameTimes.Span;
            var fps = new double[pts.Length];
            for (int i = 0; i < pts.Length; i++) fps[i] = pts[i] > 0.1 ? 1000.0 / pts[i] : 0;
            TimelineChart.FpsSeries = fps;
        }
    }

    private void Tab_Click(object? sender, RoutedEventArgs e)
    {
        PanelBoost.IsVisible = sender == TabBoost;
        PanelLib.IsVisible = sender == TabLib;
        PanelPresentMon.IsVisible = sender == TabPresentMon;
        PanelIntel.IsVisible = sender == TabIntel;
        PanelComp.IsVisible = sender == TabComp;
        if (sender == TabComp && !_compLoaded && _comp != null) { _compLoaded = true; _ = _comp.LoadAsync(); }

        foreach (var b in new[] { TabBoost, TabLib, TabPresentMon, TabIntel, TabComp })
        {
            b.Classes.Remove("Active");
            if (b == sender) b.Classes.Add("Active");
        }
        PageScroll.Offset = Vector.Zero;
    }
}
