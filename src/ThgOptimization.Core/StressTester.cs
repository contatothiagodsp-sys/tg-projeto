using System.Diagnostics;
using System.Runtime.Intrinsics;

namespace ThgOptimization;

/// <summary>Como a sessão de estresse foi encerrada, independente da frase exibida.</summary>
public enum StressTermination
{
    None,
    Completed,
    Limited,
    SensorLost,
    Cancelled,
    Failed,
}

/// <summary>Estado do ciclo de vida do motor de estresse.</summary>
public enum StressRunState
{
    Idle,
    Running,
    Stopping,
}

/// <summary>Veredito consolidado da sessão de estresse ou verificação de estabilidade.</summary>
public enum StressVerdict
{
    Inconclusive,
    Passed,
    Cancelled,
    Failed,
}

/// <summary>Retrato do teste para a tela e para o resumo final. Erros são contados desde o início do teste.</summary>
public sealed record StressSnapshot(
    bool Running,
    TimeSpan Elapsed,
    TimeSpan MaxDuration,
    bool ThermalProtection,
    long CpuBatches,
    long CpuErrors,
    long MemoryPasses,
    long MemoryErrors,
    long MemoryAllocatedBytes,
    int HardwareErrors,
    bool WheaWatched,
    double? MaxCpuTempC,
    string? StopReason,
    string? GpuStatus = null,
    int GpuErrors = 0,
    double? MaxGpuTempC = null,
    StressTermination Termination = StressTermination.None,
    TimeSpan? RequestedDuration = null)
{
    public long TotalErrors => CpuErrors + MemoryErrors + GpuErrors + (HardwareErrors == int.MaxValue ? 0 : HardwareErrors);
    public bool Failed => TotalErrors > 0;
    public TimeSpan EffectiveRequestedDuration => RequestedDuration ?? MaxDuration;
    public bool WheaAvailable => WheaWatched && HardwareErrors != int.MaxValue;
    public bool HasFullTelemetry => ThermalProtection && WheaAvailable;
    public bool DurationFulfilled =>
        Termination == StressTermination.Completed &&
        Elapsed >= EffectiveRequestedDuration &&
        EffectiveRequestedDuration <= MaxDuration;

    public StressVerdict Verdict =>
        Failed || Termination == StressTermination.Failed ? StressVerdict.Failed :
        Termination == StressTermination.Cancelled ? StressVerdict.Cancelled :
        DurationFulfilled && HasFullTelemetry ? StressVerdict.Passed :
        StressVerdict.Inconclusive;

    private static string Clock(TimeSpan t) => $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";

    /// <summary>Linha ao vivo da tela: tempo, temperatura, lotes conferidos, passadas de RAM e erros.</summary>
    public string LiveLine(double? cpuTempC, double? cpuPowerW)
    {
        var parts = new List<string> { $"Rodando {Clock(Elapsed)} de {Clock(MaxDuration)}" };
        parts.Add(cpuTempC is double t ? $"CPU {t:0.#} °C" + (MaxCpuTempC is double m ? $" (máx. {m:0.#})" : "") : "CPU sem temperatura");
        if (cpuPowerW is double w) parts.Add($"{w:0.#} W");
        if (CpuBatches > 0) parts.Add($"{CpuBatches:N0} lotes de CPU conferidos");
        if (MemoryAllocatedBytes > 0) parts.Add($"RAM {MemoryAllocatedBytes / 1073741824.0:0.#} GB · {MemoryPasses} passada(s)");
        if (GpuStatus != null) parts.Add(GpuStatus + (MaxGpuTempC is double g ? $" (máx. {g:0.#} °C)" : ""));
        parts.Add(TotalErrors == 0 ? "0 erros" : $"{TotalErrors} ERRO(S)");
        return string.Join(" · ", parts);
    }

    /// <summary>Resumo final: veredito primeiro, depois os números.</summary>
    public string Summary()
    {
        string verdict = Verdict switch
        {
            StressVerdict.Failed => "REPROVADO",
            StressVerdict.Passed => "APROVADO",
            StressVerdict.Cancelled => "Interrompido",
            _ => "INCONCLUSIVO",
        };
        var lines = new List<string> { $"{verdict} · {Clock(Elapsed)} de teste" };
        if (StopReason is { } r) lines.Add(r);
        lines.Add($"CPU: {CpuBatches:N0} lotes conferidos, {CpuErrors} erro(s)" + (MaxCpuTempC is double m ? $" · máx. {m:0.#} °C" : ""));
        if (MemoryPasses > 0 || MemoryErrors > 0) lines.Add($"RAM: {MemoryPasses} passada(s), {MemoryErrors} erro(s)");
        if (GpuStatus != null) lines.Add($"GPU: {(GpuErrors > 0 ? "caiu ou deu erro" : "sem queda")}" + (MaxGpuTempC is double g ? $" · máx. {g:0.#} °C" : ""));
        lines.Add(!WheaWatched ? "WHEA: não vigiado nesta sessão" : HardwareErrors switch
        {
            int.MaxValue => "WHEA: não foi possível vigiar",
            > 0 => $"WHEA: {HardwareErrors} erro(s) de hardware",
            _ => "WHEA: nenhum erro de hardware registrado",
        });
        if (!ThermalProtection) lines.Add("Sem sensor de temperatura: teste limitado a 5 min e sem corte térmico.");
        return string.Join("\n", lines);
    }
}

/// <summary>
/// Gera carga de CPU (todos os threads) e/ou RAM (escrita + verificação), com corte térmico, duração máxima e parada no
/// primeiro erro. A carga de CPU calcula um resultado conhecido (mapa logístico em FMA de 256 bits + xorshift de inteiros) e
/// confere cada lote: undervolt ou Curve Optimizer instável costuma errar conta antes de travar o PC, e é isso que o teste pega.
/// </summary>
public sealed class StressTester : IDisposable
{
    public const double DefaultCpuTempCutoffC = 95.0;
    public const double DefaultGpuTempCutoffC = 88.0;
    public static readonly TimeSpan DefaultMaxDuration = TimeSpan.FromMinutes(30);

    /// <summary>Sem leitura de temperatura não há corte térmico: o teste fica limitado a 5 minutos.</summary>
    public static readonly TimeSpan NoSensorMaxDuration = TimeSpan.FromMinutes(5);

    private sealed class StressRun
    {
        public readonly CancellationTokenSource Cts = new();
        public readonly List<Thread> Threads = new();
        public readonly Core.Benchmark.IStressLoad? Gpu;
        public readonly TaskCompletionSource<StressSnapshot> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task? StopTask;
        public StressRunState State = StressRunState.Running;

        public StressRun(Core.Benchmark.IStressLoad? gpu) => Gpu = gpu;
    }

    private readonly object _gate = new();
    private StressRun? _activeRun;
    private Task<StressSnapshot> _lastCompletion = Task.FromResult(new StressSnapshot(
        false, TimeSpan.Zero, TimeSpan.Zero, false, 0, 0, 0, 0, 0, 0, false, null, null));
    private long _startedAtTicks;
    private TimeSpan _stoppedElapsed;
    private bool _clockRunning;
    private long _memErrors, _memPasses, _cpuErrors, _cpuBatches;
    private int _hwErrors;
    private double _maxCpuTemp = double.NaN, _maxGpuTemp = double.NaN;
    private int _gpuErrors;
    private Core.Benchmark.IStressLoad? _gpu;
    private string? _autoStoppedReason;
    private int _termination = (int)StressTermination.None;
    private TimeSpan _maxDuration, _requestedDuration;
    private bool _wheaWatched;
    private long _watchdogTicks;

    /// <summary>Disparado exatamente uma vez por execução, após os workers e a GPU terminarem.</summary>
    public event Action<StressSnapshot>? RunCompleted;

    /// <summary>Relógio monotônico usado para duração e orçamento de perda de sensor.</summary>
    internal TimeProvider TimeProvider { get; init; } = TimeProvider.System;
    internal TimeSpan WatchdogInterval { get; init; } = TimeSpan.FromMilliseconds(500);
    internal long WatchdogTicks => Interlocked.Read(ref _watchdogTicks);

    /// <summary>Quanto tempo a leitura de temperatura pode sumir no meio do teste antes de ele parar.</summary>
    internal TimeSpan SensorLossGrace { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>Só nos testes: limita os threads de CPU e o tamanho da RAM usada.</summary>
    internal int? CpuThreadsOverride { get; init; }
    internal long? RamBytesOverride { get; init; }
    /// <summary>Só nos testes: estraga o próximo lote de CPU ou a próxima passada de RAM.</summary>
    internal volatile bool InjectCpuError, InjectRamError;

    public StressRunState State { get { lock (_gate) return _activeRun?.State ?? StressRunState.Idle; } }
    public bool Running => State != StressRunState.Idle;
    public Task<StressSnapshot> CurrentCompletion { get { lock (_gate) return _activeRun?.Completion.Task ?? _lastCompletion; } }
    public string? AutoStoppedReason => Volatile.Read(ref _autoStoppedReason);
    public long MemoryErrors => Interlocked.Read(ref _memErrors);
    public long MemoryPasses => Interlocked.Read(ref _memPasses);
    public long CpuErrors => Interlocked.Read(ref _cpuErrors);
    public long CpuBatches => Interlocked.Read(ref _cpuBatches);
    public long MemoryAllocatedBytes { get; private set; }
    /// <summary>False quando o teste começou sem leitura de temperatura da CPU.</summary>
    public bool ThermalProtection { get; private set; }
    public TimeSpan MaxDuration => _maxDuration;

    private TimeSpan CurrentElapsed()
    {
        lock (_gate)
        {
            if (!_clockRunning) return _stoppedElapsed;
            var elapsed = TimeProvider.GetElapsedTime(_startedAtTicks);
            return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
        }
    }

    public StressSnapshot Snapshot()
    {
        lock (_gate) return SnapshotLocked(Running);
    }

    private StressSnapshot SnapshotLocked(bool running)
    {
        double max = Volatile.Read(ref _maxCpuTemp), gmax = Volatile.Read(ref _maxGpuTemp);
        var gpu = Volatile.Read(ref _gpu);
        var term = (StressTermination)Volatile.Read(ref _termination);
        var elapsed = !_clockRunning ? _stoppedElapsed : TimeProvider.GetElapsedTime(_startedAtTicks);
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        return new StressSnapshot(running, elapsed, _maxDuration, ThermalProtection, CpuBatches, CpuErrors, MemoryPasses,
            MemoryErrors, MemoryAllocatedBytes, Volatile.Read(ref _hwErrors), _wheaWatched, double.IsNaN(max) ? null : max, AutoStoppedReason,
            gpu?.Status, Volatile.Read(ref _gpuErrors), double.IsNaN(gmax) ? null : gmax, term, _requestedDuration);
    }

    /// <summary>A temperatura da CPU pode ser lida agora? Sem ela, a tela pede confirmação antes de começar.</summary>
    public static bool HasTemperature(Func<double?>? cpuTemp)
    {
        try { return cpuTemp?.Invoke() is double t && double.IsFinite(t) && t > 0 && t < 150; }
        catch (Exception ex) { Infrastructure.AppLog.Debug("stresstester", ex); return false; }
    }

    public static bool HasTemperature(Func<SensorSample>? sampleReader, TimeProvider? timeProvider = null, TimeSpan? maxAge = null)
    {
        if (sampleReader == null) return false;
        try
        {
            var s = sampleReader();
            if (s.Value is not double t || !double.IsFinite(t) || t <= 0 || t >= 150) return false;
            if (s.TimestampTicks == 0) return true;
            var tp = timeProvider ?? TimeProvider.System;
            var age = tp.GetElapsedTime(s.TimestampTicks);
            return age < (maxAge ?? TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) { Infrastructure.AppLog.Debug("stresstester", ex); return false; }
    }

    private static SensorSample ReadLiveSample(Func<double?> reader, TimeProvider time)
    {
        long now = time.GetTimestamp();
        try
        {
            double? v = reader();
            return v is double t && double.IsFinite(t) && t > 0 && t < 150
                ? new SensorSample(t, now)
                : new SensorSample(null, now);
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Debug("stresstester", ex);
            return new SensorSample(null, now);
        }
    }

    private static SensorSample SafeReadSample(Func<SensorSample> reader)
    {
        try { return reader(); }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Debug("stresstester", ex);
            return default;
        }
    }

    /// <param name="cpu">Carga em todos os processadores lógicos, com o resultado conferido.</param>
    /// <param name="ram">Aloca uma fração da RAM livre e grava/verifica padrões continuamente.</param>
    /// <param name="ramFraction">Fração da memória livre a usar (0.1 a 0.9).</param>
    /// <param name="maxDuration">Tempo máximo de execução contínua (padrão 30 min; 5 min sem sensor de temperatura).</param>
    /// <param name="cpuTemp">Leitor da temperatura da CPU (°C) para o corte a 95 °C.</param>
    /// <param name="gpuTemp">Leitor opcional da temperatura da GPU (°C) para o corte a 88 °C.</param>
    /// <param name="hardwareErrors">Erros WHEA desde o início (HardwareErrorMonitor.Count). Qualquer erro para o teste.</param>
    /// <param name="gpu">Carga de GPU (processo separado). A queda dela reprova o teste; sem temperatura da GPU, vale o limite de 5 min.</param>
    /// <param name="cpuTempSample">Leitor opcional com instante monotônico da amostra de CPU.</param>
    /// <param name="gpuTempSample">Leitor opcional com instante monotônico da amostra de GPU.</param>
    public void Start(bool cpu, bool ram, double ramFraction = 0.6, TimeSpan? maxDuration = null,
                      Func<double?>? cpuTemp = null, Func<double?>? gpuTemp = null, Func<int>? hardwareErrors = null,
                      Core.Benchmark.IStressLoad? gpu = null,
                      Func<SensorSample>? cpuTempSample = null, Func<SensorSample>? gpuTempSample = null)
    {
        lock (_gate)
        {
            if (_activeRun != null) return;
            var run = new StressRun(gpu);
            _activeRun = run;
            var token = run.Cts.Token;
            Interlocked.Exchange(ref _memErrors, 0);
            Interlocked.Exchange(ref _memPasses, 0);
            Interlocked.Exchange(ref _cpuErrors, 0);
            Interlocked.Exchange(ref _cpuBatches, 0);
            Interlocked.Exchange(ref _watchdogTicks, 0);
            Volatile.Write(ref _hwErrors, 0);
            Volatile.Write(ref _maxCpuTemp, double.NaN);
            Volatile.Write(ref _maxGpuTemp, double.NaN);
            Volatile.Write(ref _gpuErrors, 0);
            Volatile.Write(ref _autoStoppedReason, null);
            Volatile.Write(ref _termination, (int)StressTermination.None);
            Volatile.Write(ref _gpu, gpu);
            MemoryAllocatedBytes = 0;
            _wheaWatched = hardwareErrors != null;

            Func<SensorSample>? cpuSampleReader = cpuTempSample ?? (cpuTemp != null ? () => ReadLiveSample(cpuTemp, TimeProvider) : null);
            Func<SensorSample>? gpuSampleReader = gpuTempSample ?? (gpuTemp != null ? () => ReadLiveSample(gpuTemp, TimeProvider) : null);

            bool needCpuTemp = cpu || ram;
            _watchCpuTemp = needCpuTemp && HasTemperature(cpuSampleReader, TimeProvider, SensorLossGrace);
            _watchGpuTemp = gpu != null && HasTemperature(gpuSampleReader, TimeProvider, SensorLossGrace);
            ThermalProtection = (!needCpuTemp || _watchCpuTemp) && (gpu == null || _watchGpuTemp);
            var requested = maxDuration ?? DefaultMaxDuration;
            _requestedDuration = requested;
            var cap = requested;
            if (!ThermalProtection && cap > NoSensorMaxDuration) cap = NoSensorMaxDuration;
            _maxDuration = cap;
            _startedAtTicks = TimeProvider.GetTimestamp();
            _stoppedElapsed = TimeSpan.Zero;
            _clockRunning = true;

            long initialCpuTicks = _watchCpuTemp && cpuSampleReader != null
                ? InitialValidSampleTicks(cpuSampleReader, _startedAtTicks)
                : _startedAtTicks;
            long initialGpuTicks = _watchGpuTemp && gpuSampleReader != null
                ? InitialValidSampleTicks(gpuSampleReader, _startedAtTicks)
                : _startedAtTicks;

            int cpuThreads = CpuThreadsOverride ?? Environment.ProcessorCount;
            // Com RAM ativa, reserva um thread para o worker de memória.
            if (cpu && ram && cpuThreads > 1 && CpuThreadsOverride == null) cpuThreads--;

            if (cpu)
            {
                // O resultado de referência sai antes da carga, com o processador frio.
                ulong expected = CpuKernel.Reference;
                for (int i = 0; i < cpuThreads; i++)
                {
                    int id = i;
                    StartThread(run, () => CpuWorker(run, token, expected), $"Stress CPU {id}");
                }
            }

            if (ram)
            {
                long bytes = RamBytesOverride ?? (long)(FreePhysicalMemory() * Math.Clamp(ramFraction, 0.1, 0.9));
                MemoryAllocatedBytes = bytes;
                StartThread(run, () => RamWorker(run, token, bytes), "Stress RAM");
            }

            if (gpu != null)
            {
                try { gpu.Start(); }
                catch (Exception ex) { Infrastructure.AppLog.Warn("stresstester", ex); }
            }

            using var watchdogReady = new ManualResetEventSlim(false);
            StartThread(run, () => WatchdogWorker(run, token, cap, cpuSampleReader, gpuSampleReader, initialCpuTicks, initialGpuTicks, hardwareErrors, watchdogReady), "Stress Watchdog");
            watchdogReady.Wait(token);
        }
    }

    private static long InitialValidSampleTicks(Func<SensorSample> reader, long fallbackTicks)
    {
        var s = SafeReadSample(reader);
        return s.TimestampTicks > 0 ? s.TimestampTicks : fallbackTicks;
    }

    private bool _watchCpuTemp, _watchGpuTemp;

    /// <summary>Guarda só o primeiro motivo e inicia a parada fora do thread que achou o problema.</summary>
    private void Fail(StressRun run, string reason, StressTermination termination)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_activeRun, run)) return;
        }
        if (Interlocked.CompareExchange(ref _autoStoppedReason, reason, null) == null)
        {
            Interlocked.CompareExchange(ref _termination, (int)termination, (int)StressTermination.None);
            _ = StopRunAsync(run, requestedByUser: false);
        }
    }

    private void WatchdogWorker(
        StressRun run,
        CancellationToken token,
        TimeSpan cap,
        Func<SensorSample>? cpuSampleReader,
        Func<SensorSample>? gpuSampleReader,
        long lastValidCpuTicks,
        long lastValidGpuTicks,
        Func<int>? hardwareErrors,
        ManualResetEventSlim watchdogReady)
    {
        long startTicks = _startedAtTicks;
        using var tickEvent = new AutoResetEvent(false);
        using var timer = TimeProvider.CreateTimer(
            _ => { try { tickEvent.Set(); } catch (ObjectDisposedException) { /* o objeto pode já ter sido liberado */ } },
            null,
            WatchdogInterval,
            WatchdogInterval);
        watchdogReady.Set();
        var handles = new WaitHandle[] { token.WaitHandle, tickEvent };

        while (WaitHandle.WaitAny(handles) == 1)
        {
            if (token.IsCancellationRequested) return;
            try
            {
                if (TimeProvider.GetElapsedTime(startTicks) >= cap)
                {
                    if (ThermalProtection && _requestedDuration <= cap)
                        Fail(run, $"Concluído: tempo máximo atingido ({cap.TotalMinutes:0.#} min).", StressTermination.Completed);
                    else
                        Fail(run, $"Limitado a {cap.TotalMinutes:0.#} min sem sensor de temperatura.", StressTermination.Limited);
                    return;
                }

                if (cpuSampleReader != null)
                {
                    var cs = SafeReadSample(cpuSampleReader);
                    if (cs.Value is double t && double.IsFinite(t) && t > 0 && t < 150)
                    {
                        if (cs.TimestampTicks > lastValidCpuTicks)
                            lastValidCpuTicks = cs.TimestampTicks;

                        double prev = Volatile.Read(ref _maxCpuTemp);
                        if (double.IsNaN(prev) || t > prev) Volatile.Write(ref _maxCpuTemp, t);
                        if (t >= DefaultCpuTempCutoffC)
                        {
                            Fail(run, $"Corte térmico: CPU atingiu {t:0.#} °C (limite {DefaultCpuTempCutoffC:0} °C).", StressTermination.Limited);
                            return;
                        }
                    }
                    if (_watchCpuTemp && TimeProvider.GetElapsedTime(lastValidCpuTicks) >= SensorLossGrace)
                    {
                        Fail(run, "Parado por segurança: a leitura de temperatura da CPU sumiu ou congelou durante o teste.", StressTermination.SensorLost);
                        return;
                    }
                }

                if (gpuSampleReader != null)
                {
                    var gs = SafeReadSample(gpuSampleReader);
                    if (gs.Value is double gt && double.IsFinite(gt) && gt > 0 && gt < 150)
                    {
                        if (gs.TimestampTicks > lastValidGpuTicks)
                            lastValidGpuTicks = gs.TimestampTicks;

                        double prev = Volatile.Read(ref _maxGpuTemp);
                        if (double.IsNaN(prev) || gt > prev) Volatile.Write(ref _maxGpuTemp, gt);
                        if (gt >= DefaultGpuTempCutoffC)
                        {
                            Fail(run, $"Corte térmico: GPU atingiu {gt:0.#} °C (limite {DefaultGpuTempCutoffC:0} °C).", StressTermination.Limited);
                            return;
                        }
                    }
                    if (_watchGpuTemp && TimeProvider.GetElapsedTime(lastValidGpuTicks) >= SensorLossGrace)
                    {
                        Fail(run, "Parado por segurança: a leitura de temperatura da GPU sumiu ou congelou durante o teste.", StressTermination.SensorLost);
                        return;
                    }
                }

                if (Volatile.Read(ref _gpu) is { Failure: { } gpuFailure } load)
                {
                    if (load.FailureIsError) Volatile.Write(ref _gpuErrors, 1);
                    Fail(run, gpuFailure, load.FailureIsError ? StressTermination.Failed : StressTermination.Cancelled);
                    return;
                }

                int hw = 0;
                try { hw = hardwareErrors?.Invoke() ?? 0; }
                catch (Exception ex) { Infrastructure.AppLog.Debug("stresstester", ex); }
                if (hw > 0)
                {
                    Volatile.Write(ref _hwErrors, hw);
                    if (hw == int.MaxValue)
                        Fail(run, "Parado: não foi possível vigiar os erros de hardware (WHEA) do Windows.", StressTermination.Limited);
                    else
                        Fail(run, $"REPROVADO: o Windows registrou {hw} erro(s) de hardware (WHEA ou reinício do driver de vídeo) durante o teste.", StressTermination.Failed);
                    return;
                }
            }
            finally
            {
                Interlocked.Increment(ref _watchdogTicks);
            }
        }
    }

    public void Dispose() => Stop();

    public Task<StressSnapshot> StopAsync()
    {
        StressRun? run;
        lock (_gate)
        {
            run = _activeRun;
            if (run == null) return _lastCompletion;
        }
        return StopRunAsync(run, requestedByUser: true);
    }

    public void Stop() => StopAsync().GetAwaiter().GetResult();

    private Task<StressSnapshot> StopRunAsync(StressRun run, bool requestedByUser)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_activeRun, run))
                return run.Completion.Task;
            if (run.StopTask == null)
            {
                run.State = StressRunState.Stopping;
                if (requestedByUser)
                    Interlocked.CompareExchange(ref _termination, (int)StressTermination.Cancelled, (int)StressTermination.None);
                run.StopTask = Task.Run(() => ExecuteStop(run));
            }
            return run.Completion.Task;
        }
    }

    private void ExecuteStop(StressRun run)
    {
        Thread[] threads;
        lock (_gate)
        {
            threads = run.Threads.ToArray();
        }
        try { run.Cts.Cancel(); }
        catch (Exception ex) { Infrastructure.AppLog.Debug("stresstester", ex); }

        try { run.Gpu?.Stop(); }
        catch (Exception ex) { Infrastructure.AppLog.Debug("stresstester", ex); }

        // O worker de RAM confere o cancelamento a cada 1 MB e o de CPU a cada lote (poucos ms): saem rápido.
        bool allJoined = true;
        foreach (var t in threads)
        {
            if (t != Thread.CurrentThread && !t.Join(10_000))
                allJoined = false;
        }
        if (allJoined)
            run.Cts.Dispose();

        StressSnapshot finalSnapshot;
        lock (_gate)
        {
            if (_clockRunning)
            {
                _stoppedElapsed = TimeProvider.GetElapsedTime(_startedAtTicks);
                if (_stoppedElapsed < TimeSpan.Zero) _stoppedElapsed = TimeSpan.Zero;
                _clockRunning = false;
            }
            MemoryAllocatedBytes = 0;
            Interlocked.CompareExchange(ref _termination, (int)StressTermination.Cancelled, (int)StressTermination.None);
            finalSnapshot = SnapshotLocked(running: false);
            _lastCompletion = Task.FromResult(finalSnapshot);
            if (ReferenceEquals(_activeRun, run))
                _activeRun = null;
        }

        MemoryRelease.Trim();
        run.Completion.TrySetResult(finalSnapshot);
        RunCompleted?.Invoke(finalSnapshot);
    }

    private void StartThread(StressRun run, ThreadStart body, string name)
    {
        // BelowNormal mantém a interface responsiva sem reduzir a carga (núcleos continuam a 100%).
        var t = new Thread(body) { IsBackground = true, Name = name, Priority = ThreadPriority.BelowNormal };
        run.Threads.Add(t);
        t.Start();
    }

    private void CpuWorker(StressRun run, CancellationToken token, ulong expected)
    {
        var state = CpuKernel.NewState();
        while (!token.IsCancellationRequested)
        {
            ulong got = CpuKernel.Run(state);
            if (InjectCpuError) { InjectCpuError = false; got ^= 1; }
            Interlocked.Increment(ref _cpuBatches);
            if (got != expected)
            {
                Interlocked.Increment(ref _cpuErrors);
                int lp = Thread.GetCurrentProcessorId();
                Fail(run, $"REPROVADO: erro de cálculo na CPU (processador lógico {lp}). O ajuste atual (undervolt, Curve Optimizer, clock ou RAM) não está estável.", StressTermination.Failed);
                return;
            }
        }
    }

    /// <summary>
    /// Blocos de 128 MB pedidos direto ao Windows (fora do .NET): ao parar, cada bloco é devolvido na hora. Antes eram
    /// arrays do .NET, que ficavam presos no heap de objetos grandes e mantinham o processo com GBs depois do teste.
    /// </summary>
    private unsafe void RamWorker(StressRun run, CancellationToken token, long totalBytes)
    {
        long chunkBytes = Math.Min(128L << 20, Math.Max(1L << 20, totalBytes));
        const long check = 128 * 1024; // confere o cancelamento a cada 1 MB
        var chunks = new List<NativeBuffer>();
        try
        {
            long allocated = 0;
            while (allocated + chunkBytes <= totalBytes && !token.IsCancellationRequested)
            {
                var b = NativeBuffer.TryAlloc(chunkBytes);
                if (b == null) break; // segue com o que conseguiu
                chunks.Add(b);
                allocated += chunkBytes;
            }
            MemoryAllocatedBytes = allocated;
            if (chunks.Count == 0) return;

            ulong pass = 0;
            while (!token.IsCancellationRequested)
            {
                pass++;
                long pattern = unchecked((long)(pass * 0x9E3779B97F4A7C15UL));
                foreach (var c in chunks)
                {
                    long* p = c.Longs; long n = c.Count;
                    for (long i = 0; i < n; i++)
                    {
                        p[i] = pattern ^ i;
                        if ((i & (check - 1)) == 0 && token.IsCancellationRequested) return;
                    }
                }
                if (InjectRamError) { InjectRamError = false; chunks[0].Longs[0] ^= 1; }
                long passErrors = 0;
                foreach (var c in chunks)
                {
                    long* p = c.Longs; long n = c.Count, errs = 0;
                    for (long i = 0; i < n; i++)
                    {
                        if (p[i] != (pattern ^ i)) errs++;
                        if ((i & (check - 1)) == 0 && token.IsCancellationRequested) break;
                    }
                    passErrors += errs;
                    if (token.IsCancellationRequested) return;
                }
                if (passErrors > 0)
                {
                    Interlocked.Add(ref _memErrors, passErrors);
                    Fail(run, $"REPROVADO: {passErrors} erro(s) na memória RAM na passada {pass}. Perfil EXPO/XMP, timings ou tensão da RAM não estão estáveis.", StressTermination.Failed);
                    return;
                }
                Interlocked.Increment(ref _memPasses);
            }
        }
        finally
        {
            foreach (var c in chunks) c.Dispose();
            chunks.Clear();
        }
    }

    private static long FreePhysicalMemory()
    {
        long avail = Optimizer.MemoryStatus().Available;
        return avail > 0 ? avail : 1L << 30;
    }
}

/// <summary>
/// Lote de carga com resposta conhecida. Ponto flutuante: mapa logístico x ← r·(x − x²) com FMA em vetores de 256 bits
/// (AVX2/FMA quando o processador tem; o resultado é o mesmo sem eles, porque FMA arredonda uma vez só em qualquer caminho).
/// O mapa é caótico: um único bit errado se espalha e muda o resultado. Inteiros: xorshift em 4 vias de 64 bits.
/// O conjunto cabe no L1/L2 (16 KB + 32 B), para a carga ficar nos núcleos e não na RAM.
/// </summary>
internal static class CpuKernel
{
    internal const int Vectors = 512;   // 512 × 4 doubles = 16 KB
    internal const int Passes = 2048;
    private const double R = 3.99;

    private static readonly Lazy<ulong> _reference = new(() => Run(NewState()));
    internal static ulong Reference => _reference.Value;

    internal sealed class State
    {
        public readonly Vector256<double>[] X = new Vector256<double>[Vectors];
        public Vector256<ulong> S;
    }

    internal static State NewState() => new();

    /// <summary>Recomeça do mesmo ponto a cada lote: todo lote tem de dar o mesmo número.</summary>
    internal static ulong Run(State st)
    {
        var x = st.X;
        for (int i = 0; i < x.Length; i++)
        {
            int k = i * 4;
            x[i] = Vector256.Create(Seed(k), Seed(k + 1), Seed(k + 2), Seed(k + 3));
        }
        var s = Vector256.Create(0x9E3779B97F4A7C15UL, 0xBF58476D1CE4E5B9UL, 0x94D049BB133111EBUL, 0xD6E8FEB86659FD93UL);
        var r = Vector256.Create(R);

        for (int pass = 0; pass < Passes; pass++)
        {
            for (int i = 0; i < x.Length; i++)
            {
                var v = x[i];
                // v − v² com um arredondamento só, depois × r.
                v = Vector256.FusedMultiplyAdd(-v, v, v) * r;
                x[i] = v;
            }
            s ^= Vector256.ShiftLeft(s, 13);
            s ^= Vector256.ShiftRightLogical(s, 7);
            s ^= Vector256.ShiftLeft(s, 17);
        }
        st.S = s;

        ulong h = 0xCBF29CE484222325UL;
        for (int i = 0; i < x.Length; i++)
        {
            var bits = x[i].AsUInt64();
            for (int l = 0; l < 4; l++) h = (h ^ bits.GetElement(l)) * 0x100000001B3UL;
        }
        for (int l = 0; l < 4; l++) h = (h ^ s.GetElement(l)) * 0x100000001B3UL;
        return h;
    }

    /// <summary>Ponto inicial entre 0,1 e 0,9, diferente em cada via e igual em todo lote.</summary>
    private static double Seed(int k) => 0.1 + 0.8 * ((k * 0.6180339887498949) % 1.0);
}
