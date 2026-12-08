using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using ThgOptimization.Services;

namespace ThgOptimization.Views.Pages;

public partial class PeripheralsPage : UserControl, ILazyPage
{
    private readonly AppSessionContext? _ctx;
    private List<UsbDevice> _lastUsb = new();

    public PeripheralsPage() => InitializeComponent();

    public PeripheralsPage(AppSessionContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
        OnActivated();
    }

    public void OnActivated()
    {
        MakerList.Children.Clear();
        foreach (var chip in MakerDrivers.Chips)
        {
            var btn = chip.Bundle != null ? new Button { Classes = { "Subtle" }, Content = "Instalar driver embutido" } : null;
            if (btn != null && _ctx != null)
            {
                var c = chip;
                btn.Click += async (_, _) =>
                {
                    btn.IsEnabled = false;
                    string msg = await MakerDrivers.InstallBundledAsync(c);
                    _ctx.Toast("Driver Maker", msg);
                    btn.IsEnabled = true;
                };
            }
            MakerList.Children.Add(new Border
            {
                Background = Application.Current?.FindResource("Hover") as IBrush,
                CornerRadius = new Avalonia.CornerRadius(8),
                Padding = new Avalonia.Thickness(12, 8),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Children =
                    {
                        new TextBlock { Text = $"{chip.Name} ({chip.Bundle ?? "via Windows Update"})", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
                        btn != null ? AssignCol(btn, 1) : new TextBlock { [Grid.ColumnProperty] = 1 }
                    }
                }
            });
        }
    }

    public void OnTick() { }

    private async void BtnScanUsb_Click(object? sender, RoutedEventArgs e)
    {
        UsbList.Children.Clear();
        var (devices, com) = await Task.Run(() => (UsbCleaner.List(), UsbCleaner.ComStatus()));
        _lastUsb = devices;
        int ghosts = devices.Count(d => !d.Present);
        TxtComStatus.Text = $"{devices.Count} dispositivos ({ghosts} fantasma(s)) · {com.InUse.Count} portas COM ativas · {com.Reserved.Count} reservas COM";
        foreach (var d in devices.Take(50))
        {
            UsbList.Children.Add(new Border
            {
                Background = Application.Current?.FindResource("Hover") as IBrush,
                CornerRadius = new Avalonia.CornerRadius(6),
                Padding = new Avalonia.Thickness(10, 6),
                Child = new TextBlock
                {
                    Text = $"{(d.Present ? "[ATIVO]" : "[FANTASMA]")} {d.Name} · {d.Detail}",
                    Classes = { d.Present ? "Fg" : "Muted" },
                    TextWrapping = TextWrapping.Wrap,
                }
            });
        }
    }

    private async void BtnCleanGhosts_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        var ghosts = _lastUsb.Where(d => !d.Present).Select(d => d.InstanceId).ToList();
        if (ghosts.Count == 0) { _ctx.Toast("USB", "Liste os dispositivos primeiro ou nenhum fantasma encontrado."); return; }
        var (removed, failed) = await Task.Run(() => UsbCleaner.Remove(ghosts));
        _ctx.Toast("Limpeza USB", $"{removed} dispositivo(s) fantasma removido(s) ({failed.Count} falha(s)).");
        BtnScanUsb_Click(null, new RoutedEventArgs());
    }

    private static Control AssignCol(Control c, int col) { c[Grid.ColumnProperty] = col; return c; }
}
