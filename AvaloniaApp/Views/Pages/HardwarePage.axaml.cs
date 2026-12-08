using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using ThgOptimization.Services;

namespace ThgOptimization.Views.Pages;

public partial class HardwarePage : UserControl, ILazyPage
{
    private readonly AppSessionContext? _ctx;

    public HardwarePage() => InitializeComponent();

    public HardwarePage(AppSessionContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
        OnActivated();
    }

    public void OnActivated()
    {
        RenderSensors();
        RenderSystem();
        RenderGpus();
    }

    public void OnTick()
    {
        if (PanelSensors.IsVisible) RenderSensors();
    }

    private void Tab_Click(object? sender, RoutedEventArgs e)
    {
        PanelSensors.IsVisible = sender == TabSensors;
        PanelSystem.IsVisible = sender == TabSystem;
        PanelGpu.IsVisible = sender == TabGpu;
        PanelDisks.IsVisible = sender == TabDisks;
        PanelNet.IsVisible = sender == TabNet;

        foreach (var b in new[] { TabSensors, TabSystem, TabGpu, TabDisks, TabNet })
        {
            b.Classes.Remove("Active");
            if (b == sender) b.Classes.Add("Active");
        }
        if (sender == TabDisks && DisksList.Children.Count == 0) BtnRefreshDisks_Click(null, new RoutedEventArgs());
    }

    private void TxtSensorSearch_TextChanged(object? sender, TextChangedEventArgs e) => RenderSensors();

    private void RenderSensors()
    {
        if (_ctx == null) return;
        string filter = TxtSensorSearch.Text ?? "";
        SensorsList.Children.Clear();
        var rows = _ctx.Monitor.Rows
            .Where(r => string.IsNullOrWhiteSpace(filter)
                     || r.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                     || r.Hardware.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Take(80);
        foreach (var r in rows)
        {
            SensorsList.Children.Add(new Border
            {
                Background = Application.Current?.FindResource("Hover") as IBrush,
                CornerRadius = new Avalonia.CornerRadius(6),
                Padding = new Avalonia.Thickness(10, 6),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("2*,2*,*,*,*"),
                    Children =
                    {
                        new TextBlock { Text = r.Hardware, Classes = { "Muted" } },
                        new TextBlock { Text = r.Name, FontWeight = FontWeight.SemiBold, [Grid.ColumnProperty] = 1 },
                        new TextBlock { Text = r.Value, FontFamily = new FontFamily("Cascadia Mono, Consolas"), [Grid.ColumnProperty] = 2 },
                        new TextBlock { Text = $"mín {r.Min}", Classes = { "Muted" }, [Grid.ColumnProperty] = 3 },
                        new TextBlock { Text = $"máx {r.Max}", Classes = { "Muted" }, [Grid.ColumnProperty] = 4 },
                    }
                }
            });
        }
        if (SensorsList.Children.Count == 0)
            SensorsList.Children.Add(new TextBlock { Text = "Nenhum sensor disponível (ou ainda inicializando).", Classes = { "Muted" } });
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
        SystemList.Children.Clear();
        foreach (var cat in _ctx.SystemInfo)
        {
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(new TextBlock { Text = cat.Header, FontWeight = FontWeight.Bold, Foreground = Application.Current?.FindResource("Accent") as IBrush });
            AppendNodes(stack, cat.Children, 0);
            SystemList.Children.Add(new Border
            {
                Background = Application.Current?.FindResource("Hover") as IBrush,
                CornerRadius = new Avalonia.CornerRadius(8),
                Padding = new Avalonia.Thickness(12, 8),
                Child = stack,
            });
        }
    }

    private static void AppendNodes(StackPanel stack, IEnumerable<InfoNode> nodes, int depth)
    {
        foreach (var n in nodes)
        {
            if (n.Children.Count > 0)
            {
                stack.Children.Add(new TextBlock { Text = n.Header, FontWeight = FontWeight.SemiBold, Margin = new Avalonia.Thickness(depth * 12, 4, 0, 0) });
                AppendNodes(stack, n.Children, depth + 1);
            }
            else
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"{n.Header}: {n.Value}",
                    Classes = { "Muted" },
                    Margin = new Avalonia.Thickness(depth * 12, 0, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                });
            }
        }
    }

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
            stack.Children.Add(new TextBlock { Text = $"{g.Name} ({g.Vendor})", FontSize = 15, FontWeight = FontWeight.Bold });
            foreach (var sec in g.Sections)
            {
                stack.Children.Add(new TextBlock { Text = sec.Header, Classes = { "SectionTitle" }, Margin = new Avalonia.Thickness(0, 6, 0, 0) });
                foreach (var item in sec.Children)
                    stack.Children.Add(new TextBlock { Text = $"{item.Header}: {item.Value}", Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap });
            }
            GpuList.Children.Add(new Border
            {
                Background = Application.Current?.FindResource("Hover") as IBrush,
                CornerRadius = new Avalonia.CornerRadius(8),
                Padding = new Avalonia.Thickness(14, 10),
                Child = stack,
            });
        }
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
            DisksList.Children.Add(new Border
            {
                Background = Application.Current?.FindResource("Hover") as IBrush,
                CornerRadius = new Avalonia.CornerRadius(8),
                Padding = new Avalonia.Thickness(12, 8),
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = $"[{card.VerdictText}] {card.Title} · {card.Meta}", FontWeight = FontWeight.SemiBold },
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
                NetList.Children.Add(new Border
                {
                    Background = Application.Current?.FindResource("Hover") as IBrush,
                    CornerRadius = new Avalonia.CornerRadius(8),
                    Padding = new Avalonia.Thickness(12, 8),
                    Child = new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            new TextBlock { Text = $"[{card.VerdictText}] {card.Title}", FontWeight = FontWeight.SemiBold },
                            new TextBlock { Text = card.Reasons, Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap },
                        }
                    }
                });
            }
        }
        finally { BtnRunNet.IsEnabled = true; }
    }
}
