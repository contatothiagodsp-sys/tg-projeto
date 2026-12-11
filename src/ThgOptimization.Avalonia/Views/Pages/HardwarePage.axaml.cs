using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ThgOptimization.Services;
using ThgOptimization.ViewModels;

namespace ThgOptimization.Views.Pages;

public partial class HardwarePage : UserControl, ILazyPage
{
    private readonly AppSessionContext? _ctx;
    private readonly HardwareViewModel? _vm;

    public HardwarePage() => InitializeComponent();

    public HardwarePage(AppSessionContext ctx)
    {
        _ctx = ctx;
        _vm = new HardwareViewModel(ctx);
        DataContext = _vm;
        InitializeComponent();
        Info = new HardwareInfoViewModel(InfoFor(ctx));
        PanelSystem.DataContext = Info;
        PanelGpu.DataContext = Info;
        PanelDisks.DataContext = Info;
        PanelNet.DataContext = Info;
        _net = new NetViewModel(NetFor(ctx.Settings));
        PanelNetExtra.DataContext = _net;
        ctx.DevicesChanged += () =>
        {
            if (PanelDisks.IsVisible && Info != null) _ = Info.RefreshDisksCommand.ExecuteAsync(null);
        };
        OnActivated();
    }

    public void OnActivated()
    {
        _vm?.SyncSensors(force: true);
        Info?.RenderSystem();
        Info?.RenderGpus();
    }

    public void OnTick()
    {
        if (PanelSensors.IsVisible || PanelFans.IsVisible)
            _vm?.SyncSensors(force: false);
        if (PanelFans.IsVisible) UpdateFanRows();
    }

    internal bool FansVisible => IsVisible && PanelFans.IsVisible;

    private void Tab_Click(object? sender, RoutedEventArgs e)
    {
        PanelSensors.IsVisible = sender == TabSensors;
        PanelFans.IsVisible = sender == TabFans;
        PanelSystem.IsVisible = sender == TabSystem;
        PanelGpu.IsVisible = sender == TabGpu;
        PanelDisks.IsVisible = sender == TabDisks;
        PanelNet.IsVisible = sender == TabNet;

        foreach (var b in new[] { TabSensors, TabFans, TabSystem, TabGpu, TabDisks, TabNet })
        {
            b.Classes.Remove("Active");
            if (b == sender) b.Classes.Add("Active");
        }
        if (sender == TabDisks && Info is { DisksLoaded: false }) _ = Info.RefreshDisksCommand.ExecuteAsync(null);
        if (sender == TabFans) ShowFans();
        if (sender == TabNet && !_netLoaded && _net != null) { _netLoaded = true; _ = _net.LoadAsync(); }
        PageScroll.Offset = Vector.Zero;
    }

    private NetViewModel? _net;
    private bool _netLoaded;
    internal NetViewModel? Net => _net;

    internal static NetServices NetFor(AppSettings s) => new(
        NetExtra.PingServersAsync,
        NetExtra.BenchmarkDnsAsync,
        (p, sec) => NetExtra.SetDns(p, sec, s),
        () => NetExtra.RestoreDns(s),
        () => s.Read(x => x.TweakBackup.ContainsKey("net.dns")),
        NetExtra.QosEnabled,
        on => NetExtra.SetQos(on, s),
        () => SensorMonitor.IsElevated);

    internal HardwareInfoViewModel? Info { get; }

    internal static HardwareInfoServices InfoFor(AppSessionContext ctx) => new(
        () => ctx.SystemInfo,
        SystemInfoCollector.Collect,
        info => ctx.SystemInfo = info as List<InfoNode> ?? info.ToList(),
        () => ctx.Gpus,
        GpuSpecDb.Describe,
        () =>
        {
            var d = DiskHealth.Read(ctx.Monitor.Rows);
            d.AddRange(BatteryInfo.Read(ctx.Monitor.Rows));
            return d;
        },
        async onStatus => await NetworkTest.Run(
            (msg, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => onStatus(msg)),
            CancellationToken.None),
        () => ctx.NavigateTo("Optimize:Ddu"));
}
