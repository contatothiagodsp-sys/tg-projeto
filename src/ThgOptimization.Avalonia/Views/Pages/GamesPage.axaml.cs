using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using ThgOptimization.Infrastructure;
using ThgOptimization.Services;
using ThgOptimization.ViewModels;

namespace ThgOptimization.Views.Pages;

public partial class GamesPage : UserControl, ILazyPage
{
    private readonly AppSessionContext? _ctx;
    private bool _loadingChecks;

    public GamesPage() => InitializeComponent();

    private readonly GameLabViewModel? _lab;
    private readonly GameLaunchViewModel? _launch;
    internal GameLabViewModel? Lab => _lab;
    internal GameLaunchViewModel? Launch => _launch;

    public GamesPage(AppSessionContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
        _lab = new GameLabViewModel(ctx.Settings, ctx.Settings.Save, LabServices(ctx));
        _launch = new GameLaunchViewModel(ctx.Settings, ctx.Settings.Save);
        PanelPresentMon.DataContext = _lab;
        LaunchCard.DataContext = _launch;
        _comp = new CompetitiveViewModel(CompetitiveFor(ctx));
        PanelComp.DataContext = _comp;
        OnActivated();
    }

    private readonly CompetitiveViewModel? _comp;
    private bool _compLoaded;
    internal CompetitiveViewModel? Comp => _comp;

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
        if (_ctx == null) return;
        _loadingChecks = true;
        var s = _ctx.Settings;
        ChkKeepBoost.IsChecked = s.BoostKeepAfterExit;
        ChkLightAgent.IsChecked = s.BoostLightAgent;
        ChkPowerPlan.IsChecked = s.GameModePowerPlan;
        ChkCleanRam.IsChecked = s.GameModeCleanRam;
        ChkProBalance.IsChecked = s.GameModeProBalance;
        ChkEcoQos.IsChecked = s.GameModeEcoQos;
        ChkQuiet.IsChecked = s.GameModeQuiet;
        ChkMaxHz.IsChecked = s.GameModeMaxRefresh;
        ChkTimer.IsChecked = s.GameModeTimer;
        ChkBarOverlay.IsChecked = string.Equals(s.OverlayLayout, "bar", StringComparison.OrdinalIgnoreCase);
        _loadingChecks = false;

        RefreshBoostVisual();
        LoadLibrary();
        LoadIntel();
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
        bool on = _ctx.BoostActive;

        GamesBoostCard.Classes.Remove("Active");
        if (on) GamesBoostCard.Classes.Add("Active");

        UiStyle.SetTone(GamesBoostBadge, on ? "Ok" : null);
        UiStyle.SetTone(DotGamesBoost, on ? "Ok" : null);
        UiStyle.SetTone(TxtGamesBoostState, on ? "Ok" : null);
        TxtGamesBoostState.Text = on ? "ATIVO" : "DESLIGADO";

        BtnToggleBoost.Classes.Remove("Primary");
        BtnToggleBoost.Classes.Remove("Danger");
        BtnToggleBoost.Classes.Add(on ? "Danger" : "Primary");
        BtnToggleBoost.Content = on ? "DESLIGAR GAME BOOST" : "ATIVAR GAME BOOST";

        TxtGamesActiveGame.Text = _ctx.GameMode is { Active: true, ActiveGameName: { } gn }
            ? $"Jogo ativo agora: {gn} · regras aplicadas"
            : on ? "GAME BOOST ativo · monitorando abertura de jogos em segundo plano"
                 : "Desligado · clique para ativar otimizações de sessão e monitoramento de jogos";

        BtnGamesOverlay.Content = _ctx.OverlayActive ? "Desligar Overlay" : "Overlay ao vivo";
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

    private void Option_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loadingChecks || _ctx == null) return;
        var s = _ctx.Settings;
        s.Mutate(() =>
        {
            s.BoostKeepAfterExit = ChkKeepBoost.IsChecked == true;
            s.BoostLightAgent = ChkLightAgent.IsChecked == true;
            s.GameModePowerPlan = ChkPowerPlan.IsChecked == true;
            s.GameModeCleanRam = ChkCleanRam.IsChecked == true;
            s.GameModeProBalance = ChkProBalance.IsChecked == true;
            s.GameModeEcoQos = ChkEcoQos.IsChecked == true;
            s.GameModeQuiet = ChkQuiet.IsChecked == true;
            s.GameModeMaxRefresh = ChkMaxHz.IsChecked == true;
            s.GameModeTimer = ChkTimer.IsChecked == true;
            s.OverlayLayout = ChkBarOverlay.IsChecked == true ? "bar" : "card";
        });
        s.RequestSave();
    }

    private async void BtnToggleBoost_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        BtnToggleBoost.IsEnabled = false;
        try { await _ctx.ToggleBoostAsync(); }
        finally { BtnToggleBoost.IsEnabled = true; RefreshBoostVisual(); }
    }

    private void BtnOverlay_Click(object? sender, RoutedEventArgs e)
    {
        _ctx?.ToggleOverlay();
        RefreshBoostVisual();
    }

    private void BtnScanGames_Click(object? sender, RoutedEventArgs e) => LoadLibrary(force: true);

    private void LoadLibrary(bool force = false)
    {
        if (_ctx == null) return;
        var custom = _ctx.Settings.CopyList(x => x.CustomGames);
        _ = Task.Run(() => GameLibrary.ScanCached(custom, force))
            .ContinueWith(t => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (t.IsFaulted) return;
                var games = t.Result;
                TxtLibCount.Text = $"{games.Count} jogo(s) encontrado(s) no PC";
                LibList.Children.Clear();
                foreach (var g in games.Take(40))
                {
                    var storePill = UiStyle.MakePill(g.Store, "AccentPill", "AccentText");
                    storePill.Margin = new Thickness(0);
                    LibList.Children.Add(new Border
                    {
                        Classes = { "TweakCard" },
                        Margin = new Thickness(6),
                        Padding = new Thickness(14, 10),
                        Child = new Grid
                        {
                            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                            Children =
                            {
                                new StackPanel
                                {
                                    Margin = new Thickness(0, 0, 10, 0),
                                    Spacing = 2,
                                    Children =
                                    {
                                        new TextBlock { Text = g.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                                        new TextBlock { Text = System.IO.Path.GetFileName(g.ExePath ?? ""), Classes = { "Muted" }, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis }
                                    }
                                },
                                AssignCol(new StackPanel
                                {
                                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                                    Spacing = 8,
                                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                                    Children = { storePill, PlayButton(g) }
                                }, 1)
                            }
                        }
                    });
                }
            }));
    }

    private static Control AssignCol(Control c, int col) { c[Grid.ColumnProperty] = col; return c; }

    private Button PlayButton(LibGame g)
    {
        var b = new Button { Classes = { "Subtle" }, Content = "Jogar…", Padding = new Thickness(10, 4) };
        b.Click += (_, _) =>
        {
            _launch?.Select(g);
            PageScroll.Offset = Vector.Zero;
        };
        return b;
    }

    private void BtnIntelHtml_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx?.Intelligence is not { } intel) return;
        TxtIntelHtml.IsVisible = true;
        if (intel.LastAnalysis is not { } a)
        {
            TxtIntelHtml.Text = "Nenhuma sessão analisada desde que o app abriu. Jogue com o GAME BOOST ligado e feche o jogo.";
            return;
        }
        try
        {
            string path = Core.Intelligence.IntelligenceHtmlReport.Save(a.Report, Core.Intelligence.SessionHealthScore.Evaluate(a.Report), a.Learning, a.Recommendations, intel.Machine);
            TxtIntelHtml.Text = $"Relatório salvo em {path}";
            Unelevated.OpenInShell(path).Process?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TxtIntelHtml.Text = "Não consegui salvar: " + ex.Message;
        }
    }

    private void BtnRefreshIntel_Click(object? sender, RoutedEventArgs e) => LoadIntel();

    private void LoadIntel()
    {
        if (_ctx?.Intelligence == null) return;
        TrendList.Children.Clear();
        var trends = _ctx.Intelligence.Store.Read(d => d.Games.Values
            .Where(g => g.History.Count > 0)
            .OrderByDescending(g => g.LastPlayed ?? DateTime.MinValue)
            .Take(8)
            .Select(g => Core.Intelligence.GameTrend.Of(g.Name, g.History))
            .ToList());
        if (trends.Count == 0)
            TrendList.Children.Add(new TextBlock { Text = "Sem sessões registradas ainda.", Classes = { "Muted" } });
        foreach (var t in trends)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,180") };
            row.Children.Add(new TextBlock { Text = t.Text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
            if (t.Low1Series.Length > 1)
                row.Children.Add(AssignCol(new Controls.SparklineControl { Values = t.Low1Series, Height = 32 }, 1));
            TrendList.Children.Add(row);
        }

        IntelList.Children.Clear();
        var entries = _ctx.Intelligence.Store.Read(d => d.History.Take(15).ToList());
        if (entries.Count == 0)
        {
            IntelList.Children.Add(new TextBlock { Text = "Nenhuma sessão analisada ainda. Jogue com o GAME BOOST ligado para registrar.", Classes = { "Muted" } });
            return;
        }
        foreach (var h in entries)
        {
            IntelList.Children.Add(new Border
            {
                Classes = { "TweakCard" },
                Padding = new Thickness(14, 10),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = $"{h.GameName} · {h.At.ToLocalTime():dd/MM HH:mm} ({h.Minutes:0.#} min)", FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = h.Headline, Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap },
                        new TextBlock
                        {
                            Text = string.Join("\n", h.Recommendations.Take(3).Select(r => "→ " + r)),
                            TextWrapping = TextWrapping.Wrap,
                            FontSize = 12.5,
                            IsVisible = h.Recommendations.Count > 0,
                        },
                    }
                }
            });
        }
    }
}
