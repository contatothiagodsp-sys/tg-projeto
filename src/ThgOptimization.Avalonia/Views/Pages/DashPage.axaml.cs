using Avalonia.Controls;
using LibreHardwareMonitor.Hardware;
using ThgOptimization.Infrastructure;
using ThgOptimization.Services;
using ThgOptimization.ViewModels;

namespace ThgOptimization.Views.Pages;

/// <summary>Página inicial (Visão Geral): apenas hospeda os gráficos sparkline. O restante fica no DashViewModel.</summary>
public partial class DashPage : UserControl, ILazyPage
{
    private readonly List<double> _cpuHist = new(40);
    private readonly List<double> _gpuHist = new(40);
    private readonly List<double> _ramHist = new(40);

    internal DashViewModel? Dash { get; }

    public DashPage() => InitializeComponent();

    public DashPage(AppSessionContext ctx)
    {
        InitializeComponent();
        Dash = new DashViewModel(DashFor(ctx));
        DataContext = Dash;
        OnActivated();
    }

    internal static DashServices DashFor(AppSessionContext ctx) => new(
        () => ctx.BoostActive,
        () => ctx.GameMode is { Active: true, ActiveGameName: { } gn } ? gn : null,
        ctx.ToggleBoostAsync,
        () => AgentClient.PurgeStandbyRamAsync(),
        Optimizer.PurgeMemoryLists,
        ctx.Toast,
        ctx.ToggleOverlay,
        ctx.NavigateTo,
        () => CryptoVault.InspectHealth(AppSettings.Folder),
        () =>
        {
            var m = ctx.Monitor;
            float? cpuClk = m.Rows
                .Where(r => r.HardwareType == HardwareType.Cpu && r.Type == SensorType.Clock && r.RawValue is > 100)
                .Select(r => r.RawValue)
                .DefaultIfEmpty(null)
                .Average();
            float? gpuPow = m.Rows
                .FirstOrDefault(r => r.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel
                                     && r.Type == SensorType.Power
                                     && r.RawValue is > 0)
                ?.RawValue;
            return new DashTelemetry(
                m.CpuLoad,
                m.CpuTemperature,
                cpuClk,
                m.GpuCoreLoad,
                m.GpuTemperature,
                gpuPow,
                NativeSystemInfo.ReadMemoryStatus(),
                ctx.Frames.GetForegroundStats(),
                ctx.OverlayActive,
                ctx.CpuName,
                ctx.Gpus.Count > 0 ? ctx.Gpus[0].Name : null);
        },
        () => AgentClient.GetStatusAsync());

    public void OnActivated()
    {
        Dash?.RefreshVault();
        OnTick();
    }

    public void OnTick()
    {
        if (Dash == null) return;
        var (cpu, gpu, ram) = Dash.Tick(DateTime.UtcNow);
        if (cpu is double cVal) Push(_cpuHist, cVal, SparkCpu);
        if (gpu is double gVal) Push(_gpuHist, gVal, SparkGpu);
        if (ram is double rVal) Push(_ramHist, rVal, SparkRam);
    }

    private static void Push(List<double> buf, double val, Controls.SparklineControl spark)
    {
        buf.Add(val);
        if (buf.Count > 40) buf.RemoveAt(0);
        spark.Values = buf.ToArray();
    }
}
