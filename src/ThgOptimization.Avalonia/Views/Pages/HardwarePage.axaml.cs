using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using LibreHardwareMonitor.Hardware;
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
        _net = new NetViewModel(NetFor(ctx.Settings));
        PanelNetExtra.DataContext = _net;
        ctx.DevicesChanged += () =>
        {
            if (PanelDisks.IsVisible) BtnRefreshDisks_Click(null, new RoutedEventArgs());
        };
        OnActivated();
    }

    public void OnActivated()
    {
        _vm?.SyncSensors(force: true);
        RenderSystem();
        RenderGpus();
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
        if (sender == TabDisks && DisksList.Children.Count == 0) BtnRefreshDisks_Click(null, new RoutedEventArgs());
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

    private void SensorCat_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        _vm.SelectedCategory = sender == ChipSenTemp ? SensorType.Temperature
                             : sender == ChipSenClock ? SensorType.Clock
                             : sender == ChipSenLoad ? SensorType.Load
                             : sender == ChipSenPower ? SensorType.Power
                             : sender == ChipSenFan ? SensorType.Fan
                             : null;
        foreach (var b in new[] { ChipSenAll, ChipSenTemp, ChipSenClock, ChipSenLoad, ChipSenPower, ChipSenFan })
        {
            b.Classes.Remove("Active");
            if (b == sender) b.Classes.Add("Active");
        }
    }

    private void BtnRefreshSystem_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        _ = Task.Run(SystemInfoCollector.Collect).ContinueWith(t =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!t.IsFaulted) { _ctx.SystemInfo = t.Result; RenderSystem(); }
            }));
    }

    private void RenderSystem()
    {
        if (_ctx == null) return;
        SystemColLeft.Children.Clear();
        SystemColRight.Children.Clear();
        int leftWeight = 0, rightWeight = 0;

        foreach (var cat in _ctx.SystemInfo)
        {
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(new TextBlock
            {
                Text = cat.Header,
                FontWeight = FontWeight.Bold,
                Classes = { "ToneText", "AccentText" },
                Margin = new Thickness(0, 0, 0, 4),
                TextWrapping = TextWrapping.Wrap,
            });
            AppendNodes(stack, cat.Children, 0);
            var card = new Border
            {
                Classes = { "TweakCard" },
                Padding = new Thickness(14, 12),
                Child = stack,
            };
            int weight = 2 + CountLeafLines(cat.Children);
            if (leftWeight <= rightWeight)
            {
                SystemColLeft.Children.Add(card);
                leftWeight += weight;
            }
            else
            {
                SystemColRight.Children.Add(card);
                rightWeight += weight;
            }
        }
    }

    private static int CountLeafLines(IEnumerable<InfoNode> nodes)
    {
        int count = 0;
        foreach (var n in nodes)
            count += n.Children.Count > 0 ? 1 + CountLeafLines(n.Children) : 1;
        return count;
    }

    private static void AppendNodes(StackPanel stack, IEnumerable<InfoNode> nodes, int depth)
    {
        foreach (var n in nodes)
        {
            if (n.Children.Count > 0)
            {
                stack.Children.Add(new TextBlock { Text = n.Header, FontWeight = FontWeight.SemiBold, Margin = new Thickness(depth * 12, 4, 0, 0) });
                AppendNodes(stack, n.Children, depth + 1);
            }
            else
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"{n.Header}: {n.Value}",
                    Classes = { "Muted" },
                    Margin = new Thickness(depth * 12, 0, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                });
            }
        }
    }

    private void BtnOpenDdu_Click(object? sender, RoutedEventArgs e) => _ctx?.NavigateTo("Optimize:Ddu");

    private void RenderGpus()
    {
        if (_ctx == null) return;
        GpuList.Children.Clear();
        if (_ctx.Gpus.Count == 0)
        {
            GpuList.Children.Add(new TextBlock { Text = "Nenhuma GPU detectada ainda.", Classes = { "Muted" } });
            return;
        }
        foreach (var g in _ctx.Gpus)
        {
            var stack = new StackPanel { Spacing = 6 };
            var vendorPill = UiStyle.MakePill(g.Vendor, "AccentPill", "AccentText");
            vendorPill.Margin = new Thickness(8, 0, 0, 0);
            var title = new TextBlock { Text = g.Name, FontSize = 15, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            header.Children.Add(title);
            header.Children.Add(vendorPill);
            vendorPill[Grid.ColumnProperty] = 1;
            stack.Children.Add(header);
            if (g.Subtitle.Length > 0) stack.Children.Add(new TextBlock { Text = g.Subtitle, Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap });
            foreach (var sec in g.Sections)
            {
                stack.Children.Add(new TextBlock { Text = sec.Header, Classes = { "SectionTitle" }, Margin = new Thickness(0, 6, 0, 0) });
                foreach (var item in sec.Children)
                    stack.Children.Add(new TextBlock { Text = $"{item.Header}: {item.Value}", Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap });
            }
            GpuList.Children.Add(new Border
            {
                Classes = { "TweakCard" },
                Padding = new Thickness(16, 12),
                Child = stack,
            });
        }
    }

    private void BtnSpecLookup_Click(object? sender, RoutedEventArgs e)
    {
        string name = TxtSpecQuery.Text ?? "";
        TxtSpecResult.Text = name.Trim().Length < 3 ? "Digite o nome da placa, por exemplo RTX 4070 ou RX 7800 XT."
            : GpuSpecDb.Describe(name) ?? $"Não encontrei \"{name.Trim()}\" no banco de especificações.";
    }

    private async void BtnRefreshDisks_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        DisksList.Children.Clear();
        var cards = await Task.Run(() =>
        {
            var d = DiskHealth.Read(_ctx.Monitor.Rows);
            d.AddRange(BatteryInfo.Read(_ctx.Monitor.Rows));
            return d;
        });
        foreach (var card in cards)
        {
            string tone = VerdictTone(card.VerdictText);
            var pill = UiStyle.MakePill(card.VerdictText, tone, tone);
            pill.Margin = new Thickness(0, 0, 8, 0);
            var title = new TextBlock { Text = $"{card.Title} · {card.Meta}", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            title[Grid.ColumnProperty] = 1;
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            header.Children.Add(pill);
            header.Children.Add(title);

            DisksList.Children.Add(new Border
            {
                Classes = { "TweakCard" },
                Padding = new Thickness(14, 10),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        header,
                        new TextBlock { Text = card.Reasons, Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap },
                    }
                }
            });
        }
    }

    private async void BtnRunNet_Click(object? sender, RoutedEventArgs e)
    {
        BtnRunNet.IsEnabled = false;
        NetList.Children.Clear();
        try
        {
            var cards = await NetworkTest.Run(
                (msg, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => TxtNetStatus.Text = msg),
                CancellationToken.None);
            TxtNetStatus.Text = "Teste de rede concluído";
            foreach (var card in cards)
            {
                string tone = VerdictTone(card.VerdictText);
                var pill = UiStyle.MakePill(card.VerdictText, tone, tone);
                pill.Margin = new Thickness(0, 0, 8, 0);
                var title = new TextBlock { Text = card.Title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
                title[Grid.ColumnProperty] = 1;
                var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                header.Children.Add(pill);
                header.Children.Add(title);

                NetList.Children.Add(new Border
                {
                    Classes = { "TweakCard" },
                    Padding = new Thickness(14, 10),
                    Child = new StackPanel
                    {
                        Spacing = 4,
                        Children =
                        {
                            header,
                            new TextBlock { Text = card.Reasons, Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap },
                        }
                    }
                });
            }
        }
        finally { BtnRunNet.IsEnabled = true; }
    }

    private static string VerdictTone(string verdict)
    {
        if (verdict.Contains("Crít", StringComparison.OrdinalIgnoreCase)
            || verdict.Contains("Ruim", StringComparison.OrdinalIgnoreCase)
            || verdict.Contains("Alerta", StringComparison.OrdinalIgnoreCase))
            return "Bad";
        if (verdict.Contains("Aten", StringComparison.OrdinalIgnoreCase)
            || verdict.Contains("Méd", StringComparison.OrdinalIgnoreCase))
            return "Warn";
        return "Ok";
    }
}
