using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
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
            var btn = chip.Bundle != null ? new Button { Classes = { "Subtle" }, Content = "Instalar driver" } : null;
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
                Classes = { "TweakCard" },
                Margin = new Thickness(6),
                Padding = new Thickness(14, 10),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Children =
                    {
                        new StackPanel
                        {
                            Margin = new Thickness(0, 0, 10, 0),
                            Spacing = 2,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                new TextBlock { Text = chip.Name, FontWeight = FontWeight.SemiBold },
                                new TextBlock { Text = chip.Bundle ?? "Via Windows Update", Classes = { "Muted" }, FontSize = 11.5 }
                            }
                        },
                        btn != null ? AssignCol(btn, 1) : new Border { [Grid.ColumnProperty] = 1 }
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
            var pill = new Border
            {
                Classes = { "Pill" },
                Background = Application.Current?.FindResource(d.Present ? "GoodSoft" : "WarnSoft") as IBrush,
                Child = new TextBlock
                {
                    Text = d.Present ? "Ativo" : "Fantasma",
                    FontSize = 10.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = Application.Current?.FindResource(d.Present ? "Good" : "Warn") as IBrush,
                }
            };

            UsbList.Children.Add(new Border
            {
                Classes = { "TweakCard" },
                Margin = new Thickness(6),
                Padding = new Thickness(14, 10),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Children =
                    {
                        new StackPanel
                        {
                            Margin = new Thickness(0, 0, 10, 0),
                            Spacing = 2,
                            Children =
                            {
                                new TextBlock { Text = d.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                                new TextBlock { Text = d.Detail, Classes = { "Muted" }, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap }
                            }
                        },
                        AssignCol(pill, 1)
                    }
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
