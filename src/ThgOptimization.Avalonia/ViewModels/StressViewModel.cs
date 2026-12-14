using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Performance;

namespace ThgOptimization.ViewModels;

/// <summary>Leitores dos sensores usados pelo stress. Cada um devolve null quando não há leitura.</summary>
public sealed record StressSensors(
    Func<double?> CpuTemp,
    Func<double?> GpuTemp,
    Func<double?> CpuPower,
    Func<double?> CpuClock,
    Func<string> GpuName,
    Func<SensorSample>? CpuTempSample = null,
    Func<SensorSample>? GpuTempSample = null)
{
    public static StressSensors From(SensorMonitor m, Func<string> gpuName) =>
        new(() => m.CpuTemperature, () => m.GpuCoreTemperature, () => m.CpuPower, () => m.CpuClockMhz, gpuName,
            () => m.CpuTempSample, () => m.GpuCoreTempSample);
}

/// <summary>
/// Tela de Stress: componentes (CPU, RAM, GPU), fração de RAM, duração, painel ao vivo com gráfico de temperatura, registro,
/// resumo com veredito e relatório de throttling, e o atalho "Validar EXPO/XMP". Sem nada de Avalonia: roda nos testes.
/// </summary>
public partial class StressViewModel : ObservableObject, IDisposable
{
    public static readonly TimeSpan[] DurationPresets = { TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2) };
    public static readonly string[] DurationLabels = { "Rápido · 10 min", "Padrão · 30 min", "Longo · 2 h" };
    public static readonly double[] RamFractions = { 0.30, 0.45, 0.60, 0.75 };
    public static readonly string[] RamLabels = { "30% da livre", "45% da livre", "60% da livre", "75% da livre" };
    public static readonly string[] GpuResolutionLabels = { "Janela 1280×720", "Janela 1920×1080", "Tela cheia" };
    public static readonly string[] GpuIntensityLabels = { "Leve", "Média", "Pesada" };
    private const int SeriesLength = 600;

    private readonly StressSensors _sensors;
    private readonly Func<string, string, string, string?, Task<bool>> _confirm;
    private readonly Func<GpuWorkerRequest, IStressLoad> _gpuFactory;
    private readonly Func<(Func<int>? Count, IDisposable? Handle)> _whea;
    private readonly StressTester _stress;
    private readonly TimeProvider _time;
    private readonly Action<bool>? _onRunningChanged;
    private readonly object _finishGate = new();
    private readonly object _logGate = new();
    private readonly List<StressSample> _samples = new();
    private readonly List<double> _cpuSeries = new(), _gpuSeries = new();
    private readonly List<string> _log = new();
    private ITimer? _sampler;
    private IDisposable? _wheaHandle;
    private Task? _stopTask;
    private TaskCompletionSource? _finishTcs;
    private bool _awaitingSummary, _ramValidation, _reportedActive, _stoppedByUser;

    [ObservableProperty] private bool _cpu = true;
    [ObservableProperty] private bool _ram = true;
    [ObservableProperty] private bool _gpu;
    [ObservableProperty] private int _ramFractionIndex = 1;
    [ObservableProperty] private int _durationIndex = 1;
    [ObservableProperty] private int _gpuResolutionIndex = 1;
    [ObservableProperty] private int _gpuIntensityIndex = 1;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanEdit), nameof(CanStop))] private bool _running;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanEdit), nameof(CanStop))] private bool _stopping;
    [ObservableProperty] private string _statusText = "Parado";
    [ObservableProperty] private string _summaryText = "";
    [ObservableProperty] private string _throttleText = "";
    [ObservableProperty] private string _logText = "";
    [ObservableProperty] private IReadOnlyList<double> _cpuTempSeries = Array.Empty<double>();
    [ObservableProperty] private IReadOnlyList<double> _gpuTempSeries = Array.Empty<double>();

    public bool CanEdit => !Running && !Stopping;
    public bool CanStop => Running && !Stopping;
    public StressTester Tester => _stress;

    /// <param name="gpuFactory">Padrão: o processo da GPU (GpuWorkerClient).</param>
    /// <param name="whea">Padrão: HardwareErrorMonitor. Count null = não deu para vigiar.</param>
    public StressViewModel(StressSensors sensors, Func<string, string, string, string?, Task<bool>> confirm,
                           Func<GpuWorkerRequest, IStressLoad>? gpuFactory = null,
                           Func<(Func<int>? Count, IDisposable? Handle)>? whea = null,
                           StressTester? tester = null,
                           TimeProvider? timeProvider = null,
                           Action<bool>? onRunningChanged = null)
    {
        _sensors = sensors;
        _confirm = confirm;
        _gpuFactory = gpuFactory ?? (r => new GpuWorkerClient(r));
        _whea = whea ?? DefaultWhea;
        _stress = tester ?? new StressTester();
        _time = timeProvider ?? _stress.TimeProvider;
        _onRunningChanged = onRunningChanged;
        _stress.RunCompleted += OnStressRunCompleted;
    }

    private static (Func<int>?, IDisposable?) DefaultWhea()
    {
        var m = new Core.Oc.HardwareErrorMonitor();
        return (m.Subscribed ? () => m.Count : null, m);
    }

    internal GpuWorkerRequest BuildGpuRequest()
    {
        var (shells, iter, msaa) = GpuIntensityIndex switch { 0 => (64, 16, 1), 2 => (192, 96, 8), _ => (128, 48, 4) };
        var (w, h) = GpuResolutionIndex == 0 ? (1280, 720) : (1920, 1080);
        return new GpuWorkerRequest(GpuWorkerRequest.Burn, w, h, GpuResolutionIndex == 2, msaa, shells, iter, Adapter: SafeGpuName());
    }

    private string SafeGpuName() { try { return _sensors.GpuName(); } catch { return ""; } }

    [RelayCommand]
    public Task StartAsync() => StartCoreAsync(ramValidation: false);

    /// <summary>VALIDAR EXPO/XMP: só RAM, 75% da livre, 30 min, com o veredito do guia de RAM no fim.</summary>
    [RelayCommand]
    public Task ValidateRamAsync()
    {
        Cpu = false; Ram = true; Gpu = false;
        RamFractionIndex = 3; DurationIndex = 1;
        return StartCoreAsync(ramValidation: true);
    }

    private async Task StartCoreAsync(bool ramValidation)
    {
        if (_stress.Running || Stopping || _awaitingSummary) return;
        if (PerCoreRunning) { StatusText = "Espere o teste por núcleo terminar."; return; }
        if (!Cpu && !Ram && !Gpu) { StatusText = "Marque pelo menos um componente: CPU, RAM ou GPU."; return; }

        bool cpuTempOk = _sensors.CpuTempSample != null
            ? StressTester.HasTemperature(_sensors.CpuTempSample, _time, _stress.SensorLossGrace)
            : StressTester.HasTemperature(_sensors.CpuTemp);
        bool gpuTempOk = _sensors.GpuTempSample != null
            ? StressTester.HasTemperature(_sensors.GpuTempSample, _time, _stress.SensorLossGrace)
            : StressTester.HasTemperature(_sensors.GpuTemp);
        var missing = new List<string>();
        if ((Cpu || Ram) && !cpuTempOk) missing.Add("da CPU");
        if (Gpu && !gpuTempOk) missing.Add("da GPU");
        if (missing.Count > 0)
        {
            bool go = await _confirm("Sem leitura de temperatura",
                $"O tHg não está conseguindo ler a temperatura {string.Join(" e ", missing)} (o driver PawnIO pode estar faltando). Sem ela, o teste não tem corte térmico.\n\n" +
                $"Se continuar, o teste roda por no máximo {StressTester.NoSensorMaxDuration.TotalMinutes:0} minutos. Acompanhe a temperatura por outro programa.",
                "Rodar 5 min mesmo assim", "Cancelar");
            if (!go) return;
        }

        ReleaseWhea();
        var (count, handle) = _whea();
        _wheaHandle = handle;
        _ramValidation = ramValidation;
        lock (_samples) _samples.Clear();
        _cpuSeries.Clear(); _gpuSeries.Clear();
        CpuTempSeries = Array.Empty<double>(); GpuTempSeries = Array.Empty<double>();
        lock (_logGate) _log.Clear();
        SummaryText = ""; ThrottleText = "";
        lock (_finishGate)
        {
            if (_stress.Running || Stopping || _awaitingSummary) return;
            _stopTask = null;
            _finishTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _stoppedByUser = false;
        }

        var duration = DurationPresets[Math.Clamp(DurationIndex, 0, DurationPresets.Length - 1)];
        double fraction = RamFractions[Math.Clamp(RamFractionIndex, 0, RamFractions.Length - 1)];
        IStressLoad? gpu = null;
        string gpuDesc = "não";
        if (Gpu)
        {
            var req = BuildGpuRequest();
            gpu = _gpuFactory(req);
            gpuDesc = $"{GpuResolutionLabels[Math.Clamp(GpuResolutionIndex, 0, 2)]}, {GpuIntensityLabels[Math.Clamp(GpuIntensityIndex, 0, 2)].ToLowerInvariant()}";
        }

        lock (_finishGate)
        {
            _awaitingSummary = true;
        }
        _stress.Start(Cpu, Ram, fraction, duration, _sensors.CpuTemp, Gpu ? _sensors.GpuTemp : null, count, gpu,
                      _sensors.CpuTempSample, Gpu ? _sensors.GpuTempSample : null);
        Log((ramValidation ? "Validação EXPO/XMP iniciada · " : "Iniciado · ") +
            $"CPU {(Cpu ? "sim" : "não")} · RAM {(Ram ? $"{fraction:P0} da livre" : "não")} · GPU {gpuDesc} · " +
            $"até {_stress.MaxDuration.TotalMinutes:0} min" + (count == null ? " · WHEA não vigiado" : ""));
        if (!_stress.ThermalProtection) Log("Sem sensor de temperatura: limite de 5 min e sem corte térmico.");
        Running = true;
        SetReportedActive(true);
        _sampler = _time.CreateTimer(_ => Sample(), null, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Tick();
    }

    private void SetReportedActive(bool active)
    {
        if (_reportedActive == active) return;
        _reportedActive = active;
        _onRunningChanged?.Invoke(active);
    }

    private void Sample()
    {
        double? cpuTemp = ReadTemp(_sensors.CpuTempSample, _sensors.CpuTemp);
        double? gpuTemp = Gpu ? ReadTemp(_sensors.GpuTempSample, _sensors.GpuTemp) : null;
        var s = new StressSample(_stress.Snapshot().Elapsed.TotalSeconds, cpuTemp, Read(_sensors.CpuPower), Read(_sensors.CpuClock), gpuTemp);
        lock (_samples) _samples.Add(s);
    }

    private double? ReadTemp(Func<SensorSample>? sampleReader, Func<double?> fallback)
    {
        if (sampleReader == null) return Read(fallback);
        try
        {
            var s = sampleReader();
            if (s.Value is not double v || !double.IsFinite(v) || v <= 0) return null;
            if (s.TimestampTicks > 0 && _time.GetElapsedTime(s.TimestampTicks) >= _stress.SensorLossGrace) return null;
            return v;
        }
        catch { return null; }
    }

    private static double? Read(Func<double?> f) { try { return f(); } catch { return null; } }

    /// <summary>Uma vez por segundo, pela página (thread da interface).</summary>
    public void Tick()
    {
        TickPerCore();
        if (_stress.Running && !Stopping)
        {
            var snap = _stress.Snapshot();
            StatusText = snap.LiveLine(Read(_sensors.CpuTemp), Read(_sensors.CpuPower));
            StressSample last;
            lock (_samples) { if (_samples.Count == 0) return; last = _samples[^1]; }
            Push(_cpuSeries, last.CpuTempC);
            CpuTempSeries = _cpuSeries.ToArray();
            if (Gpu) { Push(_gpuSeries, last.GpuTempC); GpuTempSeries = _gpuSeries.ToArray(); }
        }
        else if (_stress.State == StressRunState.Idle)
        {
            FinishOnce(_stress.Snapshot());
        }
    }

    private static void Push(List<double> series, double? v)
    {
        if (v is not double d) return;
        series.Add(d);
        if (series.Count > SeriesLength) series.RemoveAt(0);
    }

    [RelayCommand]
    public async Task StopAsync()
    {
        Task? stopTask;
        lock (_finishGate)
        {
            if (!_awaitingSummary) return;
            if (_stopTask != null)
            {
                stopTask = _stopTask;
            }
            else
            {
                _stoppedByUser = _stress.State == StressRunState.Running;
                Stopping = true;
                StatusText = "Parando…";
                stopTask = _stopTask = StopCoreAsync();
            }
        }
        await stopTask;
    }

    private async Task StopCoreAsync()
    {
        var snap = await _stress.StopAsync().ConfigureAwait(false);
        FinishOnce(snap);
        Task? waitFinish;
        lock (_finishGate) waitFinish = _finishTcs?.Task;
        if (waitFinish != null) await waitFinish.ConfigureAwait(false);
    }

    private void OnStressRunCompleted(StressSnapshot snap) => FinishOnce(snap);

    private void FinishOnce(StressSnapshot snap)
    {
        bool stoppedByUser;
        TaskCompletionSource? finishTcs;
        lock (_finishGate)
        {
            if (!_awaitingSummary) return;
            _awaitingSummary = false;
            stoppedByUser = _stoppedByUser;
            finishTcs = _finishTcs;
        }
        try
        {
            _sampler?.Dispose();
            _sampler = null;
            ReleaseWhea();
            if (stoppedByUser && snap.StopReason == null) Log("Parado pelo usuário.");
            else if (snap.StopReason is { } reason) Log(reason);
            string summary = snap.Summary();
            if (_ramValidation)
                summary += "\n\nEXPO/XMP: " + RamTuningGuide.ValidationMessage(snap.MemoryErrors, snap.MemoryPasses, snap.Elapsed, stoppedByUser || snap.Termination != StressTermination.Completed);
            SummaryText = summary;
            StressSample[] samples;
            lock (_samples) samples = _samples.ToArray();
            ThrottleText = Cpu || Ram ? ThrottleAnalyzer.Analyze(samples).Text : "";
            StatusText = snap.Verdict switch
            {
                StressVerdict.Failed => "REPROVADO",
                StressVerdict.Passed => "APROVADO",
                StressVerdict.Cancelled => "Parado",
                _ => "INCONCLUSIVO",
            };
            Log($"Fim · {StatusText} · {snap.TotalErrors} erro(s)");
            Stopping = false;
            Running = false;
            SetReportedActive(false);
        }
        finally
        {
            finishTcs?.TrySetResult();
        }
    }

    private void Log(string line)
    {
        lock (_logGate)
        {
            _log.Add($"{DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}  {line}");
            if (_log.Count > 200) _log.RemoveAt(0);
            LogText = string.Join("\n", _log);
        }
    }

    private void ReleaseWhea()
    {
        _wheaHandle?.Dispose();
        _wheaHandle = null;
    }

    // ------------------------------------------------------------ teste por núcleo

    public static readonly TimeSpan[] PerCoreDurations = { TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3) };
    public static readonly string[] PerCoreLabels = { "30 s por núcleo", "1 min por núcleo", "3 min por núcleo" };

    private CancellationTokenSource? _perCoreCts;
    internal TimeSpan? PerCoreDurationOverride { get; init; }
    private PerCoreTest? _perCore;

    [ObservableProperty] private int _perCoreIndex = 1;
    [ObservableProperty] private bool _perCoreRunning;
    [ObservableProperty] private string _perCoreText = "Testa um núcleo de cada vez, no boost máximo, onde o Curve Optimizer instável erra.";

    [RelayCommand]
    public async Task RunPerCoreAsync()
    {
        if (PerCoreRunning) return;
        if (_stress.Running) { PerCoreText = "Pare o stress antes: os dois juntos tirariam o núcleo do boost."; return; }
        var per = PerCoreDurationOverride ?? PerCoreDurations[Math.Clamp(PerCoreIndex, 0, PerCoreDurations.Length - 1)];
        _perCore = new PerCoreTest();
        _perCoreCts = new CancellationTokenSource();
        PerCoreRunning = true;
        PerCoreText = "Preparando…";
        try
        {
            var test = _perCore;
            var ct = _perCoreCts.Token;
            var report = await Task.Run(() => test.Run(per, ct));
            PerCoreText = report.Summary();
        }
        catch (Exception ex) { PerCoreText = "O teste parou: " + ex.Message; }
        finally
        {
            _perCoreCts.Dispose();
            _perCoreCts = null;
            _perCore = null;
            PerCoreRunning = false;
        }
    }

    [RelayCommand]
    public void StopPerCore() => _perCoreCts?.Cancel();

    /// <summary>Progresso do teste por núcleo, para o Tick.</summary>
    private void TickPerCore()
    {
        if (_perCore is not { } t || !PerCoreRunning || t.CoresTotal == 0) return;
        PerCoreText = $"Núcleo {t.CurrentCore} · {t.CoresDone} de {t.CoresTotal} concluídos" +
                      (Read(_sensors.CpuClock) is double mhz ? $" · {mhz:0} MHz" : "") +
                      (Read(_sensors.CpuTemp) is double c ? $" · {c:0.#} °C" : "");
    }

    public void Dispose()
    {
        _stress.RunCompleted -= OnStressRunCompleted;
        _perCoreCts?.Cancel();
        _sampler?.Dispose();
        _stress.Dispose();
        ReleaseWhea();
        SetReportedActive(false);
    }
}
