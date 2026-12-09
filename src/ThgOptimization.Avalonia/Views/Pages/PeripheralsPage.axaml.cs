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
    private List<LightDevice> _rgbDevices = new();
    private RgbEffectMode _rgbMode = RgbEffectMode.Static;

    public PeripheralsPage() => InitializeComponent();

    public PeripheralsPage(AppSessionContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
        ctx.DevicesChanged += () => BtnScanUsb_Click(null, new RoutedEventArgs());
        OnActivated();
    }

    public void OnActivated() { }
    public void OnTick() { }

    private void BtnRgbEffect_Click(object? sender, RoutedEventArgs e)
    {
        _rgbMode = sender == BtnRgbBreathing ? RgbEffectMode.Breathing
                 : sender == BtnRgbRainbow ? RgbEffectMode.Rainbow
                 : sender == BtnRgbTemp ? RgbEffectMode.TemperatureReactive
                 : RgbEffectMode.Static;
        foreach (var b in new[] { BtnRgbStatic, BtnRgbBreathing, BtnRgbRainbow, BtnRgbTemp })
        {
            b.Classes.Remove("Active");
            if (b == sender) b.Classes.Add("Active");
        }
        if (_ctx?.Rgb != null && _rgbDevices.Count > 0)
            _ctx.Rgb.Configure(_rgbDevices, _rgbMode, (0, 229, 255), 20, () => _ctx.Monitor.CpuTemperature);
    }

    private async void BtnRgbScan_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx?.Rgb == null) return;
        BtnRgbScan.IsEnabled = false;
        TxtRgbStatus.Text = "Procurando controladores RGB…";
        try
        {
            var found = await Task.Run(() =>
            {
                var list = new List<LightDevice>();
                try { var (orgb, _) = new OpenRgbBackend().ConnectAsync("127.0.0.1", 6742).GetAwaiter().GetResult(); list.AddRange(orgb); } catch { }
                try { var (ll, _) = new LianLiHubBackend().Connect(); list.AddRange(ll); } catch { }
                return list;
            });
            _rgbDevices = found;
            if (found.Count == 0)
            {
                TxtRgbStatus.Text = "Nenhum controlador ativo encontrado (inicie o OpenRGB SDK ou conecte hub compatível).";
                return;
            }
            _ctx.Rgb.Configure(found, _rgbMode, (0, 229, 255), 20, () => _ctx.Monitor.CpuTemperature);
            _ctx.Rgb.Start();
            TxtRgbStatus.Text = $"RGB ativo em {found.Count} zona(s) ({_rgbMode}).";
        }
        finally { BtnRgbScan.IsEnabled = true; }
    }

    private async void BtnRgbStop_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx?.Rgb == null) return;
        await _ctx.Rgb.StopAsync();
        TxtRgbStatus.Text = "Controle devolvido aos aplicativos/controladores originais.";
    }

    private async void BtnScanLcd_Click(object? sender, RoutedEventArgs e)
    {
        BtnScanLcd.IsEnabled = false;
        TxtLcdStatus.Text = "Procurando telas LCD USB/HID/Seriais…";
        try
        {
            var summary = await Task.Run(() =>
            {
                var known = UsbInventory.Scan().Where(d => d.Known != null && d.Known.Width > 0).ToList();
                string? revC = TuringRevC.FindAwakePort();
                if (known.Count == 0 && revC == null) return "Nenhuma tela LCD dedicada detectada no momento.";
                return $"{known.Count} tela(s) conhecida(s) detectada(s)" + (revC != null ? $" · Turing Rev C em {revC}" : "") + ".";
            });
            TxtLcdStatus.Text = summary;
        }
        finally { BtnScanLcd.IsEnabled = true; }
    }

    private async void BtnScanUsb_Click(object? sender, RoutedEventArgs e)
    {
        UsbList.Children.Clear();
        var (devices, com) = await Task.Run(() => (UsbCleaner.List(), UsbCleaner.ComStatus()));
        _lastUsb = devices;
        int ghosts = devices.Count(d => !d.Present);
        TxtComStatus.Text = $"{devices.Count} dispositivos ({ghosts} fantasma(s)) · {com.InUse.Count} portas COM ativas · {com.Reserved.Count} reservas COM";
        foreach (var d in devices.Take(50))
        {
            string tone = d.Present ? "Ok" : "Warn";
            var pill = UiStyle.MakePill(d.Present ? "Ativo" : "Fantasma", tone, tone);
            pill.Margin = new Thickness(0);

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
