using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThgOptimization.Core.Benchmark;

namespace ThgOptimization.ViewModels;

/// <summary>Último resultado de um teste: o que vai para a tela e para o cartão de compartilhar.</summary>
public sealed record BenchOutcome(string Test, double Score, string Unit, IReadOnlyList<string> Details, string? Comparison, string? Reference, DateTime Date)
{
    public string Text => $"{Score:N0} {Unit}" + (Details.Count > 0 ? " · " + string.Join(" · ", Details) : "") +
                          (Comparison != null ? "\n" + Comparison : "") + (Reference != null ? "\n" + Reference : "");
}

/// <summary>
/// Tela de Benchmarks: render de CPU (multi e single), CPU de jogo (simulação), GPU (cena de jogo em processo separado),
/// com histórico, comparação com a nota anterior e a melhor, referência de PCs iguais e cartão para compartilhar.
/// </summary>
public partial class BenchViewModel : ObservableObject
{
    public static readonly string[] GpuResolutionLabels = { "1920×1080", "2560×1440" };

    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly Func<string> _cpuName, _gpuName;
    private readonly Func<GpuWorkerRequest, GpuWorkerClient> _gpuFactory;
    private readonly Dictionary<string, BenchOutcome> _last = new();
    private CancellationTokenSource? _cts;
    private Func<(double Progress, string Text)>? _progressSource;
    private GpuWorkerClient? _gpu;

    /// <summary>Só nos testes: encurta a simulação de jogo.</summary>
    internal TimeSpan SimDuration { get; init; } = TimeSpan.FromSeconds(20);
    internal TimeSpan GpuDuration { get; init; } = TimeSpan.FromSeconds(60);
    internal string? CardFolder { get; init; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle))] private bool _busy;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private int _gpuResolutionIndex;
    [ObservableProperty] private string _cpuMultiText = "Ainda não medido";
    [ObservableProperty] private string _cpuSingleText = "Ainda não medido";
    [ObservableProperty] private string _simText = "Ainda não medido";
    [ObservableProperty] private string _gpuText = "Ainda não medido";
    [ObservableProperty] private string _historyText = "";
    [ObservableProperty] private string _shareText = "";

    public bool Idle => !Busy;

    public BenchViewModel(AppSettings settings, Action save, Func<string> cpuName, Func<string> gpuName,
                          Func<GpuWorkerRequest, GpuWorkerClient>? gpuFactory = null)
    {
        _settings = settings;
        _save = save;
        _cpuName = cpuName;
        _gpuName = gpuName;
        _gpuFactory = gpuFactory ?? (r => new GpuWorkerClient(r));
        foreach (string test in new[] { BenchTests.CpuMulti, BenchTests.CpuSingle, BenchTests.GameSim, BenchTests.GpuGame })
            if (BenchHistory.For(Records(), test).FirstOrDefault() is { } r)
                SetText(test, $"Último: {r.Summary} ({r.Date:dd/MM HH:mm})");
        RefreshHistory();
    }

    public BenchOutcome? Last(string test) => _last.TryGetValue(test, out var o) ? o : null;

    public void Tick()
    {
        if (!Busy || _progressSource == null) return;
        var (p, text) = _progressSource();
        Progress = Math.Clamp(p, 0, 1);
        ProgressText = text;
    }

    [RelayCommand] public Task RunCpuMultiAsync() => RunCpuAsync(Environment.ProcessorCount, BenchTests.CpuMulti);
    [RelayCommand] public Task RunCpuSingleAsync() => RunCpuAsync(1, BenchTests.CpuSingle);

    private async Task RunCpuAsync(int threads, string test)
    {
        if (!Begin()) return;
        var renderer = new BenchRenderer();
        _progressSource = () => (renderer.BucketsTotal > 0 ? renderer.BucketsDone / (double)renderer.BucketsTotal : 0,
                           $"Renderizando com {threads} thread(s) · {renderer.BucketsDone} de {renderer.BucketsTotal} blocos");
        var ct = _cts!.Token;
        try
        {
            var r = await Task.Run(() => renderer.Run(threads, TimeSpan.Zero, ct));
            if (ct.IsCancellationRequested) { SetText(test, "Cancelado"); return; }
            var refLine = test == BenchTests.CpuMulti ? ReferenceBenchmarks.Load()?.FindCpu(_cpuName(), "bench-mult", r.Score)?.Line : null;
            Record(test, r.Score, "pts", new[] { $"{threads} thread(s)", $"{r.Seconds:0.0} s", _cpuName() }, refLine);
        }
        catch (Exception ex) { SetText(test, "Falhou: " + ex.Message); }
        finally { End(); }
    }

    [RelayCommand]
    public async Task RunSimAsync()
    {
        if (!Begin()) return;
        var sim = new GameSimBench();
        _progressSource = () => (sim.Progress, sim.FramesDone > 0 ? $"Simulando 30 mil unidades · {sim.CurrentFps:0} FPS" : "Aquecendo (2 s)…");
        var ct = _cts!.Token;
        try
        {
            var r = await Task.Run(() => sim.Run(SimDuration, ct));
            if (ct.IsCancellationRequested) { SetText(BenchTests.GameSim, "Cancelado"); return; }
            Record(BenchTests.GameSim, r.Score, "FPS", new[] { $"1% low {r.Low1Fps:0}", $"thread principal {r.MainThreadMs:0.00} ms", _cpuName() }, null);
        }
        catch (Exception ex) { SetText(BenchTests.GameSim, "Falhou: " + ex.Message); }
        finally { End(); }
    }

    [RelayCommand]
    public async Task RunGpuAsync()
    {
        if (!Begin()) return;
        var (w, h) = GpuResolutionIndex == 1 ? (2560, 1440) : (1920, 1080);
        var client = _gpuFactory(new GpuWorkerRequest(GpuWorkerRequest.Game, w, h, Seconds: (int)GpuDuration.TotalSeconds, Adapter: _gpuName()));
        _gpu = client;
        _progressSource = () => (client.Progress, client.Fps > 0 ? $"Cena de jogo {w}×{h} · {client.Fps:0} FPS" : "Abrindo a cena de jogo…");
        try
        {
            client.Start();
            var r = await client.Completion;
            if (r == null)
            {
                SetText(BenchTests.GpuGame, client.Failure ?? (_cts!.IsCancellationRequested ? "Cancelado" : "Interrompido"));
                return;
            }
            string adapter = r.Adapter ?? client.Adapter;
            var refLine = ReferenceBenchmarks.Load()?.FindGpu(adapter, "game", $"{r.Height}p", r.GameScore)?.Line;
            Record(BenchTests.GpuGame, r.GameScore, "pts", new[] { $"{r.AvgFps:0.0} FPS médio", $"1% low {r.Low1Fps:0.0}", $"{r.Width}×{r.Height}", adapter }, refLine);
        }
        catch (Exception ex) { SetText(BenchTests.GpuGame, "Falhou: " + ex.Message); }
        finally
        {
            client.Dispose();
            _gpu = null;
            End();
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        _cts?.Cancel();
        _gpu?.Stop();
    }

    /// <summary>Resultados medidos fora daqui (RAM e disco) entram no mesmo histórico.</summary>
    public void RecordExternal(string test, double score, string summary)
    {
        _settings.Mutate(() => BenchHistory.Add(_settings.BenchRecords, new BenchRecord(DateTime.Now, test, score, summary)));
        SaveQuietly();
        RefreshHistory();
    }

    /// <summary>Grava o cartão do último resultado do teste em Imagens e devolve o caminho (null = nada medido nesta sessão).</summary>
    [RelayCommand]
    private void SaveCard(string test) => Share(test);

    public string? Share(string test)
    {
        if (Last(test) is not { } o) { ShareText = "Rode o teste antes de compartilhar."; return null; }
        try
        {
            byte[] png = ShareCard.Render(o.Test, o.Score, o.Unit, o.Details, o.Reference, o.Date);
            string path = ShareCard.Save(png, o.Test, o.Date, CardFolder);
            ShareText = "Cartão salvo em " + path;
            return path;
        }
        catch (Exception ex)
        {
            ShareText = "Não foi possível salvar o cartão: " + ex.Message;
            return null;
        }
    }

    private bool Begin()
    {
        if (Busy) return false;
        Busy = true;
        _cts = new CancellationTokenSource();
        Progress = 0;
        ProgressText = "Iniciando…";
        return true;
    }

    private void End()
    {
        _progressSource = null;
        _cts?.Dispose();
        _cts = null;
        Progress = 0;
        ProgressText = "";
        Busy = false;
    }

    private void Record(string test, double score, string unit, IReadOnlyList<string> details, string? reference)
    {
        string? cmp = BenchHistory.Compare(Records(), test, score);
        var outcome = new BenchOutcome(test, score, unit, details.Where(d => !string.IsNullOrWhiteSpace(d)).ToList(), cmp, reference, DateTime.Now);
        _last[test] = outcome;
        var record = new BenchRecord(outcome.Date, test, score, $"{score:N0} {unit}" + (details.Count > 0 ? " · " + details[0] : ""));
        _settings.Mutate(() => BenchHistory.Add(_settings.BenchRecords, record));
        SaveQuietly();
        SetText(test, outcome.Text);
        RefreshHistory();
    }

    private List<BenchRecord> Records() => _settings.CopyList(s => s.BenchRecords);

    private void SaveQuietly()
    {
        try { _save(); } catch (Exception ex) { Infrastructure.AppLog.Warn("bench", ex); }
    }

    private void SetText(string test, string text)
    {
        switch (test)
        {
            case BenchTests.CpuMulti: CpuMultiText = text; break;
            case BenchTests.CpuSingle: CpuSingleText = text; break;
            case BenchTests.GameSim: SimText = text; break;
            case BenchTests.GpuGame: GpuText = text; break;
        }
    }

    private void RefreshHistory()
    {
        var lines = new List<string>();
        foreach (var group in Records().GroupBy(r => r.Test))
        {
            var items = group.OrderByDescending(r => r.Date).Take(5).ToList();
            double best = group.Max(r => r.Score);
            lines.Add($"{BenchTests.Label(group.Key)} · melhor {best:N0}");
            lines.AddRange(items.Select(r => $"   {r.Date:dd/MM HH:mm}  {r.Summary}"));
        }
        HistoryText = lines.Count > 0 ? string.Join("\n", lines) : "Nenhum resultado ainda.";
    }
}
