using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.Services;
using ThgOptimization.ViewModels;

namespace ThgOptimization.Views.Pages;

/// <summary>Stress, Benchmarks e Ferramentas. Stress e Benchmarks vivem nos ViewModels; aqui ficam as abas e as ferramentas antigas.</summary>
public partial class BenchPage : UserControl, ILazyPage, IDisposable
{
    private readonly AppSessionContext? _ctx;
    private readonly StressViewModel? _stressVm;
    private readonly BenchViewModel? _benchVm;
    private QuickValidationSnapshot? _before;

    public BenchPage() => InitializeComponent();

    public BenchPage(AppSessionContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
        // A página fica guardada entre as trocas de aba: o stress continua ao sair dela. Quem encerra é o botão Parar,
        // os limites do teste ou o fechamento do app (MainWindow descarta as páginas).
        _stressVm = new StressViewModel(StressSensors.From(ctx.Monitor, MainGpuName), ctx.ConfirmAsync,
            timeProvider: ctx.TimeProvider, onRunningChanged: ctx.SetStressActive);
        _benchVm = new BenchViewModel(ctx.Settings, ctx.Settings.Save, () => ctx.CpuName, MainGpuName);
        _diagVm = new DiagnosticsViewModel(ctx.Settings, ctx.Settings.Save, DiagnosticsFor(ctx));
        PanelStress.DataContext = _stressVm;
        PanelBench.DataContext = _benchVm;
        PanelDiag.DataContext = _diagVm;
        _ocVm = BuildOcViewModel(ctx, out _ocHardwareKey);
        PanelOc.DataContext = _ocVm;
        ctx.HardwareReadyChanged += OnHardwareChanged;
        ctx.DevicesChanged += OnHardwareChanged;
    }

    private readonly DiagnosticsViewModel? _diagVm;
    private OcViewModel? _ocVm;
    private string _ocHardwareKey = "";
    private bool _ocLoaded, _pendingOcRefresh;
    internal OcViewModel? Oc => _ocVm;

    private static string HardwareKeyFor(AppSessionContext ctx, GpuInfo? gpu) =>
        $"{gpu?.Vendor}|{gpu?.Name}|{gpu?.NvmlHandle.ToInt64() ?? 0}|{ctx.CpuName}";

    private OcViewModel BuildOcViewModel(AppSessionContext ctx, out string key)
    {
        var gpu = MainGpu(ctx);
        key = HardwareKeyFor(ctx, gpu);
        var ocSensors = StressSensors.From(ctx.Monitor, MainGpuName);
        var services = ctx.OcServicesFactory?.Invoke(ctx, gpu, ocSensors) ?? OcFor(ctx, gpu, ocSensors);
        if (services.CurrentHardwareToken == null)
            services = services with { CurrentHardwareToken = () => MainGpu(ctx) is { } cur ? HardwareKeyFor(ctx, cur) : null };
        return new OcViewModel(ctx.Settings, ctx.Settings.Save, services);
    }

    private void OnHardwareChanged()
    {
        _pendingOcRefresh = true;
        Dispatcher.UIThread.Post(TryRefreshOcPanel);
    }

    private void TryRefreshOcPanel()
    {
        if (_ctx == null) return;
        string currentKey = HardwareKeyFor(_ctx, MainGpu(_ctx));
        if (!_pendingOcRefresh && string.Equals(currentKey, _ocHardwareKey, StringComparison.Ordinal))
            return;
        if (_ocVm != null && (!_ocVm.Idle || _ocVm.HasPendingRevert))
        {
            _pendingOcRefresh = true;
            return;
        }
        _pendingOcRefresh = false;
        if (string.Equals(currentKey, _ocHardwareKey, StringComparison.Ordinal))
            return;
        var old = _ocVm;
        _ocVm = BuildOcViewModel(_ctx, out _ocHardwareKey);
        PanelOc.DataContext = _ocVm;
        _ocLoaded = false;
        old?.Dispose();
        if (PanelOc.IsVisible && _ocVm != null)
        {
            _ocLoaded = true;
            _ = _ocVm.LoadSlowAsync();
        }
    }

    private static GpuInfo? MainGpu(AppSessionContext ctx)
    {
        var gpus = ctx.Gpus;
        if (gpus == null || gpus.Count == 0) return null;
        var candidates = gpus.Select(g => new GpuAdapterCandidate(g.Name, g.VramBytes,
            g.Name.Contains("Basic Render", StringComparison.OrdinalIgnoreCase) || g.Name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase),
            $"{g.Vendor}|{g.Name}")).ToList();
        var selection = GpuAdapterSelector.Select(candidates, "");
        return selection.Succeeded ? gpus[selection.Index] : null;
    }

#pragma warning disable THGOC001 // os provedores de offset passam pela trava OcGate antes de tocar no hardware
    internal static OcServices OcFor(AppSessionContext ctx, GpuInfo? gpu, StressSensors sensors) => new(
        Nvidia: () => gpu is { Vendor: "NVIDIA", NvmlHandle: var h } && h != IntPtr.Zero ? new Core.Oc.NvmlGpuTuningDevice(h) : null,
        OffsetProvider: () => gpu switch
        {
            { Vendor: "NVIDIA", NvmlHandle: var h } when h != IntPtr.Zero => new Core.Oc.NvidiaGpuProvider(new Core.Oc.NvmlOcTransport(h), isSimulated: false),
            { Vendor: "AMD" } => new Core.Oc.AmdGpuProvider(new Core.Oc.AmdAdlxOverdriveTransport(), isSimulated: false),
            _ => null,
        },
        GpuName: gpu?.Name ?? "",
        GpuVendor: gpu?.Vendor ?? "",
        CpuName: ctx.CpuName,
        Confirm: ctx.ConfirmAsync,
        IsAdmin: () => SensorMonitor.IsElevated,
        ArmWatchdog: Core.Oc.OcWatchdog.Arm,
        DisarmWatchdog: Core.Oc.OcWatchdog.Disarm,
        RecentErrors: () => OcCheck.ErrorsSince(DateTime.Now.AddDays(-7)),
        Motherboard: OcCheck.Motherboard,
        Backends: Core.Oc.OcSetupAdvisor.ProbeBackends,
        GpuWorker: r => new GpuWorkerClient(r),
        Whea: () =>
        {
            var m = new Core.Oc.HardwareErrorMonitor();
            return (m.Subscribed ? () => m.Count : null, m);
        },
        Sensors: sensors,
        NewStress: () => new StressTester(),
        SetGpuBeta: on => Core.Oc.OcGate.GpuBetaOptIn = on,
        TimeProvider: ctx.TimeProvider,
        SetStressActive: ctx.SetStressActive);
#pragma warning restore THGOC001
    internal StressViewModel? Stress => _stressVm;
    internal BenchViewModel? Bench => _benchVm;
    internal DiagnosticsViewModel? Diag => _diagVm;

    internal static DiagnosticsServices DiagnosticsFor(AppSessionContext ctx) => new(
        Crash: changes => Core.Diagnostics.CrashDoctor.Run(changes),
        Validate: () => QuickSystemValidator.Run("Driver", ctx.BoostActive, null, ctx.Tweaks.Count, null, null, CancellationToken.None),
        CurrentDriver: () => Core.Intelligence.UpdateRegression.Fingerprint().Driver,
        Journal: () => ctx.Intelligence?.Store.Read(d => d.Journal.ToList()) ?? new List<Core.Intelligence.ActionRecord>(),
        SystemReport: () => ReportBuilder.Save(ReportBuilder.Collect(ctx.SystemInfo, ctx.Gpus, ctx.Monitor.Rows.ToList(),
                                                                     ctx.Settings.CopyList(s => s.BenchRecords), AppUpdater.Current.ToString())),
        Bundle: (desc, ct) => Infrastructure.DiagnosticBundle.BuildAsync(ctx.Settings, ctx.Monitor, ctx.Gpus,
                                                                         ctx.SystemInfo.Select(ReportBuilder.ToNode).Where(n => n != null).Cast<ReportNode>().ToList(), desc, ct),
        Open: path => Unelevated.OpenInShell(path).Process?.Dispose());

    /// <summary>A placa dedicada primeiro: é nela que o teste de GPU tem de rodar.</summary>
    private string MainGpuName() => _ctx == null ? "" : MainGpu(_ctx)?.Name ?? "";

    public void Dispose()
    {
        if (_ctx != null)
        {
            _ctx.HardwareReadyChanged -= OnHardwareChanged;
            _ctx.DevicesChanged -= OnHardwareChanged;
        }
        _stressVm?.Dispose();
        _benchVm?.Cancel();
        _ocVm?.Dispose();
    }

    public void OnActivated() => TryRefreshOcPanel();

    public void OnTick()
    {
        if (_ctx == null) return;
        if (_pendingOcRefresh) TryRefreshOcPanel();
        _stressVm?.Tick();
        _benchVm?.Tick();
        _ocVm?.Tick();
        if (PanelOc.IsVisible && _ocVm?.Idle == true) _ocVm.UpdateState();
        if (PanelTools.IsVisible && _ctx.Frames.GetForegroundStats() is { } fg && fg.RecentFrameTimes.Length > 1)
            ChartFrametime.FrameTimesMs = fg.RecentFrameTimes.ToArray();
    }

    private void Tab_Click(object? sender, RoutedEventArgs e)
    {
        PanelStress.IsVisible = sender == TabStress;
        PanelBench.IsVisible = sender == TabBench;
        PanelTools.IsVisible = sender == TabTools;
        PanelDiag.IsVisible = sender == TabDiag;
        PanelOc.IsVisible = sender == TabOc;
        if (sender == TabDiag) _diagVm?.RefreshDriverStatus();
        if (sender == TabOc && !_ocLoaded && _ocVm != null) { _ocLoaded = true; _ = _ocVm.LoadSlowAsync(); }
        foreach (var b in new[] { TabStress, TabBench, TabTools, TabDiag, TabOc })
        {
            b.Classes.Remove("Active");
            if (b == sender) b.Classes.Add("Active");
        }
        PageScroll.Offset = Vector.Zero;
    }

    private async void BtnValBefore_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        _before = await RunValidatorAsync("Antes");
        if (_before != null)
            TxtValResult.Text = $"[Antes] CPU {_before.CpuResponseScore:0.#} pts · Jitter p99 {_before.SchedulerWakeP99Us:0} us · Banda {_before.RamBandwidthGBs:0.0} GB/s · Latência {_before.RamLatencyNs:0.0} ns · Timer {_before.TimerResMs:0.##} ms";
    }

    private async void BtnValAfter_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        var after = await RunValidatorAsync("Depois");
        if (after == null) return;
        if (_before == null)
        {
            TxtValResult.Text = $"[Atual] CPU {after.CpuResponseScore:0.#} pts · Jitter p99 {after.SchedulerWakeP99Us:0} us · Banda {after.RamBandwidthGBs:0.0} GB/s · Latência {after.RamLatencyNs:0.0} ns";
            return;
        }
        var cmp = QuickSystemValidator.Compare(_before, after);
        TxtValResult.Text = $"{cmp.Headline}\n{cmp.Summary}\n" +
            string.Join("\n", cmp.Rows.Select(r => $"• {r.Metric}: {r.Before} → {r.After} ({r.DeltaText})"));
    }

    internal Task<QuickValidationSnapshot?> RunValidatorAsync(string label) =>
        RunValidatorAsync(label, run: null);

    internal async Task<QuickValidationSnapshot?> RunValidatorAsync(string label, Func<QuickValidationSnapshot>? run)
    {
        if (run == null && _ctx == null) return null;
        BtnValBefore.IsEnabled = BtnValAfter.IsEnabled = false;
        try
        {
            var snapshot = await Task.Run(() => run != null
                ? run()
                : QuickSystemValidator.Run(
                    label,
                    _ctx!.BoostActive,
                    null,
                    _ctx.Tweaks.Count,
                    null,
                    msg => Dispatcher.UIThread.Post(() => TxtValStatus.Text = msg),
                    CancellationToken.None));
            TxtValStatus.Text = "Concluído.";
            return snapshot;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            TxtValStatus.Text = "Falhou: " + Infrastructure.FriendlyError.Of(ex);
            return null;
        }
        finally
        {
            BtnValBefore.IsEnabled = BtnValAfter.IsEnabled = true;
        }
    }

    private async void BtnRamBench_Click(object? sender, RoutedEventArgs e)
    {
        BtnRamBench.IsEnabled = false;
        TxtRamBench.Text = "Medindo latência e largura de banda (AVX2)…";
        try
        {
            var res = await Task.Run(() =>
            {
                double lat = MemoryBench.MeasureLatencyNs(CancellationToken.None);
                var (read, copy) = MemoryBench.MeasureBandwidth(CancellationToken.None);
                return (lat, read, copy);
            });
            string text = $"Latência: {res.lat:0.0} ns · Leitura: {res.read:0.0} GB/s · Cópia: {res.copy:0.0} GB/s";
            TxtRamBench.Text = text;
            _benchVm?.RecordExternal(BenchTests.Memory, res.read, text);
        }
        catch (Exception ex) { TxtRamBench.Text = $"Erro: {ex.Message}"; }
        finally { BtnRamBench.IsEnabled = true; }
    }

    private async void BtnDiskBench_Click(object? sender, RoutedEventArgs e)
    {
        BtnDiskBench.IsEnabled = false;
        TxtDiskBench.Text = "Testando leitura/escrita sequencial e aleatória…";
        try
        {
            string root = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var res = await Task.Run(() => DiskBench.Run(root, 128, (msg, _) => Dispatcher.UIThread.Post(() => TxtDiskBench.Text = msg), CancellationToken.None));
            string text = $"{res.Drive}: Seq Leitura {res.SeqReadMBs:0} MB/s · Seq Escrita {res.SeqWriteMBs:0} MB/s · 4K Q1 {res.ReadIopsQ1:0} IOPS";
            TxtDiskBench.Text = text;
            _benchVm?.RecordExternal(BenchTests.Disk, res.SeqReadMBs, text);
        }
        catch (Exception ex) { TxtDiskBench.Text = $"Erro: {ex.Message}"; }
        finally { BtnDiskBench.IsEnabled = true; }
    }

    private async void BtnLatency_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        BtnLatency.IsEnabled = false;
        TxtLatency.Text = "Medindo DPC e ISR por 15 segundos…";
        try
        {
            var res = await Task.Run(() => LatencyTest.Run(15, msg => Dispatcher.UIThread.Post(() => TxtLatency.Text = msg), CancellationToken.None));
            _ctx.LastLatency = res;
            TxtLatency.Text = $"{res.Verdict} · Máx {res.MaxUs:0} us · {res.Events} eventos · Drivers: {res.Drivers.Count}";
        }
        catch (Exception ex) { TxtLatency.Text = $"Erro: {ex.Message}"; }
        finally { BtnLatency.IsEnabled = true; }
    }
}
