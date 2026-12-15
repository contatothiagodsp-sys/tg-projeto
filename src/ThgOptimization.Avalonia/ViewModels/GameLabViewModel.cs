using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThgOptimization.Core.Benchmark;

namespace ThgOptimization.ViewModels;

/// <summary>Jogo em primeiro plano, visto pelo Modo Jogo.</summary>
public sealed record ActiveGame(int Pid, string Name);

/// <summary>O que a aba de medição de jogo usa do sistema. Os testes trocam cada peça.</summary>
public sealed record GameLabServices(
    Func<ActiveGame?> Game,
    Func<LoadSample> Sample,
    Func<int, TimeSpan, Action<int>, List<double>, CancellationToken, Task<PresentMonSummary?>> Capture,
    Action<PresentMonSummary> Captured,
    Action<string> Open);

/// <summary>
/// Aba "Medir e comparar" dos Jogos: gargalo ao vivo (1 amostra/s, exportável em CSV), medição de 30 s pelo PresentMon com a latência
/// do clique à tela e o Performance Lab A/B (capturas repetidas de cada configuração, teste estatístico e relatório HTML).
/// </summary>
public partial class GameLabViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly GameLabServices _svc;
    private readonly Stopwatch _sinceSample = new();
    private BottleneckSession? _live;
    private CancellationTokenSource? _cts;
    private readonly List<BenchmarkSession> _a = new(), _b = new();
    private readonly List<PresentMonSummary> _pmA = new(), _pmB = new();
    private string _experimentId = NewId();
    private string? _experimentGame;
    private AbComparison? _lastComparison;

    internal TimeSpan CaptureDuration { get; init; } = TimeSpan.FromSeconds(30);
    internal string? Folder { get; init; }
    internal TimeSpan LabCaptureDuration => CaptureDuration + TimeSpan.FromSeconds(BenchLabFlow.CaptureMarginSeconds);
    internal BenchLabFlow.LabCaptureCheck? LastCaptureCheck { get; private set; }
    internal int LabDiscards { get; private set; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle))] private bool _busy;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(LiveButtonText))] private bool _liveOn;
    public string LiveButtonText => LiveOn ? "Parar o gargalo ao vivo" : "Ligar o gargalo ao vivo";
    [ObservableProperty] private string _liveTitle = "Gargalo ao vivo desligado";
    [ObservableProperty] private string _liveAdvice = "Ligue durante o jogo: a cada segundo o app vê o que está segurando o FPS.";
    [ObservableProperty] private string _liveDistribution = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _resultText = "Nenhuma captura realizada nesta sessão.";
    [ObservableProperty] private string _latencyText = "";
    [ObservableProperty] private string _labelA = "Sem a mudança";
    [ObservableProperty] private string _labelB = "Com a mudança";
    [ObservableProperty] private string _labText = "";
    [ObservableProperty] private string _labHistory = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasLastFile))] private string? _lastFile;

    public bool Idle => !Busy;
    public bool HasLastFile => LastFile != null;
    public int CountA => _a.Count;
    public int CountB => _b.Count;
    public string LabCounts => $"A: {_a.Count} captura(s) · B: {_b.Count} captura(s) · próxima sugerida: {BenchLabFlow.NextSlot(_a.Count, _b.Count)}";

    public GameLabViewModel(AppSettings settings, Action save, GameLabServices services)
    {
        _settings = settings;
        _save = save;
        _svc = services;
        RefreshHistory();
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];

    private void RefreshHistory()
    {
        var list = _settings.CopyList(s => s.AbComparisons);
        LabHistory = list.Count == 0 ? "" : "Testes anteriores:\n" + string.Join("\n", list.Take(8).Select(c => "• " + BenchLabFlow.HistoryLine(c)));
    }

    // ------------------------------------------------------------ gargalo ao vivo

    [RelayCommand]
    private void ToggleLive()
    {
        LiveOn = !LiveOn;
        if (LiveOn)
        {
            _live = new BottleneckSession { Duration = TimeSpan.FromHours(6) };
            _sinceSample.Restart();
            LiveTitle = "Medindo…";
            LiveAdvice = "Volte ao jogo: a primeira leitura sai em 1 segundo.";
            LiveDistribution = "";
        }
        else _sinceSample.Stop();
    }

    /// <summary>Chamado pelo relógio da janela. Uma amostra por segundo no máximo.</summary>
    public void Tick()
    {
        if (!LiveOn || _live == null || _sinceSample.ElapsedMilliseconds < 900) return;
        _sinceSample.Restart();
        LoadSample s;
        try { s = _svc.Sample(); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { Infrastructure.AppLog.Debug("gargalo", ex); return; }
        AddLive(s);
    }

    internal void AddLive(LoadSample s)
    {
        if (_live == null) return;
        _live.Add(s);
        var l = _live.Last!.Value;
        LiveTitle = BottleneckAnalyzer.Title(l) + (s.Fps is double fps and > 0 ? $" · {fps:0} FPS" : "");
        LiveAdvice = BottleneckAnalyzer.Advice(_live.Main ?? l);
        LiveDistribution = $"{_live.Count} s medidos · " + string.Join(" · ", _live.Distribution().Select(d => $"{BottleneckAnalyzer.Title(d.Limiter)} {d.Pct:0}%"));
    }

    [RelayCommand]
    private void ExportLive()
    {
        if (_live == null || _live.Count == 0) { LiveDistribution = "Nada para exportar: ligue o gargalo ao vivo durante o jogo."; return; }
        try
        {
            string game = _svc.Game()?.Name ?? "jogo";
            LastFile = GameLab.SaveText($"{DateTime.Now:yyyyMMdd-HHmmss}-{GameLab.SafeName(game)}-gargalo.csv", _live.Csv(), Folder);
            LiveDistribution += $"\nCSV salvo em {LastFile}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LiveDistribution += "\nNão consegui salvar: " + ex.Message; }
    }

    // ------------------------------------------------------------ captura de 30 s

    private async Task<(PresentMonSummary? Summary, List<double> Frames)?> CaptureAsync(ActiveGame game, TimeSpan duration)
    {
        _cts = new CancellationTokenSource();
        var frames = new List<double>();
        StatusText = $"Capturando {duration.TotalSeconds:0} s de {game.Name}…";
        try
        {
            var summary = await _svc.Capture(game.Pid, duration, n => Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusText = $"{n} frames capturados…"), frames, _cts.Token);
            StatusText = summary == null ? "Nenhum frame capturado: o jogo estava minimizado ou em pausa?" : "Concluído.";
            if (summary != null) _svc.Captured(summary);
            return (summary, frames);
        }
        catch (OperationCanceledException) { StatusText = "Captura cancelada."; return null; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or System.ComponentModel.Win32Exception)
        {
            Infrastructure.AppLog.Warn("presentmon", ex);
            StatusText = "Falhou: " + Infrastructure.FriendlyError.Of(ex);
            return null;
        }
        finally { _cts.Dispose(); _cts = null; }
    }

    public static string Describe(PresentMonSummary s) =>
        $"{s.Application} ({s.Runtime}) · {s.AvgFps:0.0} FPS médios · 1% low {s.Low1Fps:0.0} FPS" +
        (s.GpuBusyRatio is double g ? $" · GPU ocupada {g:P0} do frame" : "") + $"\nVeredito: {s.Verdict}";

    [RelayCommand]
    private Task Measure() => RunBusy(async () =>
    {
        if (_svc.Game() is not { } game)
        {
            StatusText = "Abra um jogo com o GAME BOOST ativo para medir.";
            return;
        }
        var r = await CaptureAsync(game, CaptureDuration);
        if (r?.Summary is not { } s) return;
        ResultText = Describe(s);
        LatencyText = GameLab.LatencyText(s);
    });

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    private async Task RunBusy(Func<Task> work)
    {
        if (Busy) return;
        Busy = true;
        try { await work(); }
        finally { Busy = false; }
    }

    // ------------------------------------------------------------ Performance Lab A/B

    [RelayCommand] private Task CaptureA() => CaptureSlot("A");
    [RelayCommand] private Task CaptureB() => CaptureSlot("B");

    private Task CaptureSlot(string slot) => RunBusy(async () =>
    {
        if (_svc.Game() is not { } game)
        {
            StatusText = "Abra um jogo com o GAME BOOST ativo para medir.";
            return;
        }
        if (BenchLabFlow.GameConflict(_experimentGame, game.Name) is { } conflict) { LabText = conflict; return; }
        var requested = LabCaptureDuration;
        var r = await CaptureAsync(game, requested);
        if (r is not { Summary: { } s } ok) return;
        var check = BenchLabFlow.CheckCapture(requested.TotalSeconds, ok.Frames, game.Name, _svc.Game()?.Name);
        LastCaptureCheck = check;
        Infrastructure.AppLog.Info("lab", $"Captura {slot} de {game.Name}: solicitada={check.RequestedSeconds:0.0} s, útil={check.UsefulSeconds:0.00} s, motivo={check.Reason}");
        if (!check.Accepted) { LabDiscards++; LabText = check.Reason; return; }
        string label = (slot == "A" ? LabelA : LabelB).Trim();
        if (label.Length > BenchLabFlow.MaxLabelLength) label = label[..BenchLabFlow.MaxLabelLength];
        var session = GameLab.Session(game.Name, DateTime.Now, check.Frames, label, _experimentId, slot);
        _experimentGame ??= game.Name;
        (slot == "A" ? _a : _b).Add(session);
        (slot == "A" ? _pmA : _pmB).Add(s);
        _settings.Mutate(() => BenchLabFlow.RememberSession(_settings.BenchLabSessions, session));
        _save();
        LabText = $"Captura {slot}: {session.AvgFps:0.0} FPS · 1% low {session.Low1Fps:0.0}.\n{LabCounts}";
        OnPropertyChanged(nameof(LabCounts));
        if (_a.Count > 0 && _b.Count > 0) Compare();
    });

    private void Compare()
    {
        var cmp = FrameTimeStatistics.Compare(_a, _b, aIsBaseline: true) with { ExperimentId = _experimentId, ComparedAt = DateTime.Now };
        _lastComparison = cmp;
        _settings.Mutate(() => BenchLabFlow.RememberComparison(_settings.AbComparisons, cmp));
        _save();
        string pm = _pmA.Count >= Core.Intelligence.ExperimentEvaluator.MinRuns && _pmB.Count >= Core.Intelligence.ExperimentEvaluator.MinRuns
            ? "\n" + BenchLabFlow.SummarizePresentMonAb(_pmA, _pmB)
            : $"\nPara um resultado firme, faça {Core.Intelligence.ExperimentEvaluator.MinRuns} capturas de cada lado (alterne A e B).";
        LabText = $"{cmp.Verdict}\nFPS médio {cmp.AvgFpsDeltaPct:+0.0;-0.0;0}% · 1% low {cmp.Low1DeltaPct:+0.0;-0.0;0}% · engasgos {cmp.StutterDeltaPct:+0;-0;0}%" +
                  (cmp.PValue is double p ? $" · p = {p:0.000}" : "") + pm + "\n" + LabCounts;
        RefreshHistory();
    }

    [RelayCommand]
    private void SaveLabReport()
    {
        if (_lastComparison == null) { LabText = "Faça ao menos uma captura de cada lado antes do relatório."; return; }
        try
        {
            LastFile = BenchmarkReport.Save(_lastComparison, null, Folder);
            LabText += $"\nRelatório salvo em {LastFile}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LabText += "\nNão consegui salvar: " + ex.Message; }
    }

    [RelayCommand]
    private void NewTest()
    {
        _a.Clear(); _b.Clear(); _pmA.Clear(); _pmB.Clear();
        _experimentId = NewId();
        _experimentGame = null;
        _lastComparison = null;
        LabText = "Teste novo. Capture A (sem a mudança), aplique a mudança e capture B. Repita alternando.";
        OnPropertyChanged(nameof(LabCounts));
    }

    [RelayCommand]
    private void OpenLast()
    {
        if (LastFile != null) _svc.Open(LastFile);
    }
}
