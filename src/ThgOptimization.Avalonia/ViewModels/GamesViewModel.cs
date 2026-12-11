using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThgOptimization.Core.Intelligence;

namespace ThgOptimization.ViewModels;

/// <summary>As chaves do Modo Jogo na aba GAME BOOST, como ficam guardadas nas configurações.</summary>
public sealed record GameOptions(
    bool KeepBoost, bool LightAgent, bool PowerPlan, bool CleanRam, bool ProBalance,
    bool EcoQos, bool Quiet, bool MaxHz, bool Timer, bool BarOverlay);

/// <summary>O que a página Jogos usa de fora. Os testes trocam tudo por falsos.</summary>
public sealed record GamesServices(
    Func<GameOptions> ReadOptions,
    Action<GameOptions> SaveOptions,
    Func<bool> BoostActive,
    Func<Task> ToggleBoost,
    Func<string?> ActiveGame,
    Func<bool> OverlayActive,
    Action ToggleOverlay,
    Func<bool, IReadOnlyList<LibGame>> ScanGames,
    Action<LibGame> SelectGame,
    Func<IReadOnlyList<GameTrendResult>?> Trends,
    Func<IReadOnlyList<DiagnosisEntry>?> Sessions,
    Func<string?> SaveIntelHtml,
    Action<string> Open);

public sealed partial class LibGameRow(LibGame game, Action<LibGame> play)
{
    public string Name => game.Name;
    public string File => System.IO.Path.GetFileName(game.ExePath ?? "");
    public string Store => game.Store;

    [RelayCommand]
    private void Play() => play(game);
}

public sealed record TrendRow(string Text, double[] Series)
{
    public bool HasSeries => Series.Length > 1;
}

public sealed record SessionRow(string Title, string Headline, string Recommendations)
{
    public bool HasRecommendations => Recommendations.Length > 0;
}

/// <summary>
/// Página Jogos: estado do GAME BOOST, chaves do Modo Jogo, biblioteca e histórico inteligente. A linha do tempo de FPS
/// continua no code-behind (é um controle de desenho). Sem Avalonia: roda nos testes.
/// </summary>
public sealed partial class GamesViewModel : ObservableObject
{
    private readonly GamesServices _svc;
    private bool _loading;

    public GamesViewModel(GamesServices services) => _svc = services;

    /// <summary>Ao escolher "Jogar…" num jogo da lista: a página sobe para o cartão de lançamento.</summary>
    public event Action? GameSelected;

    // ---- GAME BOOST ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BoostStateText), nameof(BoostButtonText), nameof(ActiveGameText))]
    private bool _boostOn;
    [ObservableProperty] private bool _overlayOn;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveGameText))]
    private string? _activeGame;
    [ObservableProperty] private bool _toggling;

    public string BoostStateText => BoostOn ? "ATIVO" : "DESLIGADO";
    public string BoostButtonText => BoostOn ? "DESLIGAR GAME BOOST" : "ATIVAR GAME BOOST";
    public string OverlayButtonText => OverlayOn ? "Desligar Overlay" : "Overlay ao vivo";
    public string ActiveGameText => ActiveGame is { } gn
        ? $"Jogo ativo agora: {gn} · regras aplicadas"
        : BoostOn ? "GAME BOOST ativo · monitorando abertura de jogos em segundo plano"
                  : "Desligado · clique para ativar otimizações de sessão e monitoramento de jogos";

    partial void OnOverlayOnChanged(bool value) => OnPropertyChanged(nameof(OverlayButtonText));

    public void RefreshBoost()
    {
        BoostOn = _svc.BoostActive();
        ActiveGame = _svc.ActiveGame();
        OverlayOn = _svc.OverlayActive();
    }

    [RelayCommand]
    private async Task ToggleBoost()
    {
        if (Toggling) return;
        Toggling = true;
        try { await _svc.ToggleBoost(); }
        finally { Toggling = false; RefreshBoost(); }
    }

    [RelayCommand]
    private void ToggleOverlay()
    {
        _svc.ToggleOverlay();
        RefreshBoost();
    }

    // ---- Modo Jogo ----
    [ObservableProperty] private bool _keepBoost;
    [ObservableProperty] private bool _lightAgent;
    [ObservableProperty] private bool _powerPlan;
    [ObservableProperty] private bool _cleanRam;
    [ObservableProperty] private bool _proBalance;
    [ObservableProperty] private bool _ecoQos;
    [ObservableProperty] private bool _quiet;
    [ObservableProperty] private bool _maxHz;
    [ObservableProperty] private bool _timer;
    [ObservableProperty] private bool _barOverlay;

    public void LoadOptions()
    {
        var o = _svc.ReadOptions();
        _loading = true;
        try
        {
            KeepBoost = o.KeepBoost; LightAgent = o.LightAgent; PowerPlan = o.PowerPlan; CleanRam = o.CleanRam;
            ProBalance = o.ProBalance; EcoQos = o.EcoQos; Quiet = o.Quiet; MaxHz = o.MaxHz; Timer = o.Timer; BarOverlay = o.BarOverlay;
        }
        finally { _loading = false; }
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading) return;
        if (e.PropertyName is nameof(KeepBoost) or nameof(LightAgent) or nameof(PowerPlan) or nameof(CleanRam) or nameof(ProBalance)
            or nameof(EcoQos) or nameof(Quiet) or nameof(MaxHz) or nameof(Timer) or nameof(BarOverlay))
            _svc.SaveOptions(new GameOptions(KeepBoost, LightAgent, PowerPlan, CleanRam, ProBalance, EcoQos, Quiet, MaxHz, Timer, BarOverlay));
    }

    // ---- Biblioteca ----
    public ObservableCollection<LibGameRow> Games { get; } = new();
    [ObservableProperty] private string _libraryText = "Biblioteca de jogos instalada";
    [ObservableProperty] private bool _scanning;

    [RelayCommand]
    private Task Scan() => LoadLibraryAsync(force: true);

    public async Task LoadLibraryAsync(bool force = false)
    {
        if (Scanning) return;
        Scanning = true;
        try
        {
            IReadOnlyList<LibGame> games;
            try { games = await Task.Run(() => _svc.ScanGames(force)); }
            catch (Exception ex)
            {
                Infrastructure.AppLog.Warn("jogos", ex);
                return;
            }
            LibraryText = $"{games.Count} jogo(s) encontrado(s) no PC";
            Games.Clear();
            foreach (var g in games.Take(40)) Games.Add(new LibGameRow(g, Play));
        }
        finally { Scanning = false; }
    }

    private void Play(LibGame g)
    {
        _svc.SelectGame(g);
        GameSelected?.Invoke();
    }

    // ---- Histórico inteligente ----
    public ObservableCollection<TrendRow> Trends { get; } = new();
    public ObservableCollection<SessionRow> Sessions { get; } = new();
    [ObservableProperty] private bool _noTrends;
    [ObservableProperty] private bool _noSessions;
    [ObservableProperty] private string _intelHtmlText = "";

    public bool ShowIntelHtml => IntelHtmlText.Length > 0;
    partial void OnIntelHtmlTextChanged(string value) => OnPropertyChanged(nameof(ShowIntelHtml));

    [RelayCommand]
    public void RefreshIntel()
    {
        var trends = _svc.Trends();
        var sessions = _svc.Sessions();
        if (trends == null || sessions == null) return; // inteligência desligada: a aba fica como está
        Trends.Clear();
        foreach (var t in trends) Trends.Add(new TrendRow(t.Text, t.Low1Series));
        NoTrends = Trends.Count == 0;
        Sessions.Clear();
        foreach (var h in sessions)
            Sessions.Add(new SessionRow(
                $"{h.GameName} · {h.At.ToLocalTime():dd/MM HH:mm} ({h.Minutes:0.#} min)",
                h.Headline,
                string.Join("\n", h.Recommendations.Take(3).Select(r => "→ " + r))));
        NoSessions = Sessions.Count == 0;
    }

    [RelayCommand]
    private void ExportIntelHtml()
    {
        try
        {
            if (_svc.SaveIntelHtml() is not { } path)
            {
                IntelHtmlText = "Nenhuma sessão analisada desde que o app abriu. Jogue com o GAME BOOST ligado e feche o jogo.";
                return;
            }
            IntelHtmlText = $"Relatório salvo em {path}";
            _svc.Open(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            IntelHtmlText = "Não consegui salvar: " + ex.Message;
        }
    }
}
