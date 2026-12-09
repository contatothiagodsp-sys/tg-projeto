using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using ThgOptimization.Infrastructure;
using ThgOptimization.Services;

namespace ThgOptimization.Views.Pages;

public partial class GamesPage : UserControl, ILazyPage
{
    private readonly AppSessionContext? _ctx;
    private bool _loadingChecks;

    public GamesPage() => InitializeComponent();

    public GamesPage(AppSessionContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
        OnActivated();
    }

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
        if (_ctx.LastCapture is { } last) TxtPmResult.Text = DescribeCapture(last);
    }

    internal static string DescribeCapture(Core.Benchmark.PresentMonSummary s) =>
        $"{s.Application} ({s.Runtime}) · {s.AvgFps:0.0} FPS médios · 1% low {s.Low1Fps:0.0} FPS · Latência tela: {s.AvgDisplayLatencyMs:0.0} ms\nVeredito: {s.Verdict}";

    public void OnTick() => RefreshBoostVisual();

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

        foreach (var b in new[] { TabBoost, TabLib, TabPresentMon, TabIntel })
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
                                AssignCol(storePill, 1)
                            }
                        }
                    });
                }
            }));
    }

    private static Control AssignCol(Control c, int col) { c[Grid.ColumnProperty] = col; return c; }

    private async void BtnMeasurePm_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        if (_ctx.GameMode is not { Active: true, ActiveGamePid: int pid })
        {
            var key = GlobalHotkeys.Get(_ctx.Settings, HotkeyAction.Measure);
            TxtPmStatus.Text = key.Disabled
                ? "Abra um jogo com o GAME BOOST ativo para medir."
                : $"Abra um jogo com o GAME BOOST ativo para medir, ou aperte {GlobalHotkeys.Text(key)} dentro de qualquer jogo.";
            return;
        }
        BtnMeasurePm.IsEnabled = false;
        TxtPmStatus.Text = "Preparando Intel PresentMon…";
        try
        {
            await PresentMonTool.EnsureAsync(CancellationToken.None);
            TxtPmStatus.Text = "Capturando 30 s de frames…";
            var summary = await PresentMonTool.CaptureAsync(pid, TimeSpan.FromSeconds(30),
                frames => Avalonia.Threading.Dispatcher.UIThread.Post(() => TxtPmStatus.Text = $"{frames} frames capturados…"),
                CancellationToken.None);
            if (summary != null) _ctx.LastCapture = summary;
            TxtPmResult.Text = summary != null ? DescribeCapture(summary) : "Nenhum frame capturado durante a janela.";
            TxtPmStatus.Text = "Concluído.";
        }
        catch (Exception ex)
        {
            AppLog.Warn("presentmon", ex);
            TxtPmStatus.Text = $"Falhou: {FriendlyError.Of(ex)}";
        }
        finally
        {
            BtnMeasurePm.IsEnabled = true;
        }
    }

    private void BtnRefreshIntel_Click(object? sender, RoutedEventArgs e) => LoadIntel();

    private void LoadIntel()
    {
        if (_ctx?.Intelligence == null) return;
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
                    }
                }
            });
        }
    }
}
