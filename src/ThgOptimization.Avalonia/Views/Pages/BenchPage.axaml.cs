using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Oc;
using ThgOptimization.Services;

namespace ThgOptimization.Views.Pages;

public partial class BenchPage : UserControl, ILazyPage, IDisposable
{
    private readonly AppSessionContext? _ctx;
    private readonly StressTester _stress = new();
    private HardwareErrorMonitor? _whea;
    private bool _stressShown;
    private QuickValidationSnapshot? _before;

    public BenchPage() => InitializeComponent();

    public BenchPage(AppSessionContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
        // A página fica guardada entre as trocas de aba: o teste de estresse continua ao sair dela. Quem encerra é o
        // botão Parar, o limite de temperatura ou o fechamento do app (MainWindow descarta as páginas).
    }

    public void Dispose()
    {
        _stress.Dispose();
        ReleaseWhea();
    }

    /// <summary>Durações dos presets, na ordem do ComboBox.</summary>
    internal static readonly TimeSpan[] StressPresets = { TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2) };

    public void OnActivated() { }
    public void OnTick()
    {
        if (_ctx == null) return;
        if (_stress.Running)
            TxtStressStatus.Text = _stress.Snapshot().LiveLine(_ctx.Monitor.CpuTemperature, _ctx.Monitor.CpuPower);
        else if (_stressShown)
            ShowStressSummary();
        if (_ctx.Frames.GetForegroundStats() is { } fg && fg.RecentFrameTimes.Length > 1)
            ChartFrametime.FrameTimesMs = fg.RecentFrameTimes.ToArray();
    }

    /// <summary>Uma vez por teste, quando ele termina (botão, tempo, temperatura ou erro).</summary>
    private void ShowStressSummary()
    {
        _stressShown = false;
        ReleaseWhea();
        TxtStressStatus.Text = _stress.Snapshot().Summary();
        BtnStressStart.IsEnabled = true;
        BtnStressStop.IsEnabled = false;
        CmbStressDuration.IsEnabled = true;
    }

    private void ReleaseWhea()
    {
        _whea?.Dispose();
        _whea = null;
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

    private async Task<QuickValidationSnapshot?> RunValidatorAsync(string label)
    {
        if (_ctx == null) return null;
        BtnValBefore.IsEnabled = BtnValAfter.IsEnabled = false;
        try
        {
            return await Task.Run(() => QuickSystemValidator.Run(
                label,
                _ctx.BoostActive,
                0,
                _ctx.Tweaks.Count,
                0,
                msg => Dispatcher.UIThread.Post(() => TxtValStatus.Text = msg),
                CancellationToken.None));
        }
        finally
        {
            TxtValStatus.Text = "Concluído.";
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
            TxtRamBench.Text = $"Latência: {res.lat:0.0} ns · Leitura: {res.read:0.0} GB/s · Cópia: {res.copy:0.0} GB/s";
        }
        catch (Exception ex) { TxtRamBench.Text = $"Erro: {ex.Message}"; }
        finally { BtnRamBench.IsEnabled = true; }
    }

    private async void BtnStressStart_Click(object? sender, RoutedEventArgs e)
    {
        if (_stress.Running) return;
        Func<double?> cpuTemp = () => _ctx?.Monitor.CpuTemperature;
        if (!StressTester.HasTemperature(cpuTemp))
        {
            // Sem temperatura não há corte térmico: só segue com o "sim" do usuário, e por no máximo 5 minutos.
            bool go = _ctx != null && await _ctx.ConfirmAsync(
                "Sem leitura de temperatura",
                "O tHg não está conseguindo ler a temperatura da CPU (o driver PawnIO pode estar faltando). Sem ela, o teste não tem corte térmico.\n\n" +
                $"Se continuar, o teste roda por no máximo {StressTester.NoSensorMaxDuration.TotalMinutes:0} minutos. Acompanhe a temperatura por outro programa.",
                "Rodar 5 min mesmo assim", "Cancelar");
            if (!go) return;
        }

        ReleaseWhea();
        _whea = new HardwareErrorMonitor();
        Func<int>? whea = _whea.Subscribed ? () => _whea?.Count ?? 0 : null;
        int preset = Math.Clamp(CmbStressDuration.SelectedIndex, 0, StressPresets.Length - 1);

        _stress.Start(cpu: true, ram: true, ramFraction: 0.45, maxDuration: StressPresets[preset],
            cpuTemp: cpuTemp, hardwareErrors: whea);
        _stressShown = true;
        BtnStressStart.IsEnabled = false;
        BtnStressStop.IsEnabled = true;
        CmbStressDuration.IsEnabled = false;
        TxtStressStatus.Text = _stress.Snapshot().LiveLine(_ctx?.Monitor.CpuTemperature, _ctx?.Monitor.CpuPower);
    }

    private void BtnStressStop_Click(object? sender, RoutedEventArgs e)
    {
        _stress.Stop();
        ShowStressSummary();
    }

    private async void BtnDiskBench_Click(object? sender, RoutedEventArgs e)
    {
        BtnDiskBench.IsEnabled = false;
        TxtDiskBench.Text = "Testando leitura/escrita sequencial e aleatória…";
        try
        {
            string root = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var res = await Task.Run(() => DiskBench.Run(root, 128, (msg, _) => Dispatcher.UIThread.Post(() => TxtDiskBench.Text = msg), CancellationToken.None));
            TxtDiskBench.Text = $"{res.Drive}: Seq Leitura {res.SeqReadMBs:0} MB/s · Seq Escrita {res.SeqWriteMBs:0} MB/s · 4K Q1 {res.ReadIopsQ1:0} IOPS";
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
