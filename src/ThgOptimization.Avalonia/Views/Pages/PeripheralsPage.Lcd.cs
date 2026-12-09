using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using ThgOptimization.Infrastructure;
using ThgOptimization.Services;

namespace ThgOptimization.Views.Pages;

/// <summary>Periféricos › LCD Studio: uma tela escolhida por vez, com a configuração dela, prévia e envio.</summary>
public partial class PeripheralsPage
{
    private LcdScreen? _lcdSel;
    private bool _lcdLoading;
    private readonly Dictionary<string, Button> _lcdCards = new();
    private DateTime _lcdPreviewAt;
    private bool _lcdHooked;

    private async void BtnScanLcd_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx?.Lcd is not { } lcd) return;
        if (!_lcdHooked)
        {
            _lcdHooked = true;
            lcd.StateChanged += s => Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowLcdState(s));
        }
        BtnScanLcd.IsEnabled = false;
        TxtLcdStatus.Text = "Procurando telas…";
        try
        {
            TxtLcdStatus.Text = await lcd.RefreshAsync();
            BuildLcdScreens();
        }
        catch (Exception ex)
        {
            AppLog.Warn("lcd", ex);
            TxtLcdStatus.Text = "Não foi possível procurar: " + FriendlyError.Of(ex);
        }
        finally { BtnScanLcd.IsEnabled = true; }
    }

    private void BuildLcdScreens()
    {
        if (_ctx?.Lcd is not { } lcd) return;
        LcdScreensPanel.Children.Clear();
        _lcdCards.Clear();
        foreach (var s in lcd.Screens)
        {
            var screen = s;
            var b = new Button { Classes = { "FilterChip" }, Margin = new(0, 0, 8, 6) };
            b.Click += (_, _) => SelectLcd(screen);
            _lcdCards[s.Key] = b;
            LcdScreensPanel.Children.Add(b);
            ShowLcdState(s);
        }
        var keep = _lcdSel?.Key;
        SelectLcd(lcd.Screens.FirstOrDefault(x => x.Key == keep) ?? lcd.Screens.FirstOrDefault());
    }

    private void ShowLcdState(LcdScreen s)
    {
        if (!_lcdCards.TryGetValue(s.Key, out var b) || _ctx?.Lcd is not { } lcd) return;
        var cfg = lcd.Config(s);
        string mark = s.Ok == true ? "● " : s.Ok == false ? "✕ " : "○ ";
        string sent = s.Ok == true && cfg.LastSent is DateTime t && s.Kind != "file" ? $" · {t:HH:mm}" : "";
        b.Content = $"{mark}{s.Label} · {s.State}{sent}";
        ToolTip.SetTip(b, s.Kind == "file" ? "Monta o quadro e salva como JPEG" : $"{s.Target.Width}×{s.Target.Height}{(s.Target.Round ? " redonda" : "")}");
    }

    private void SelectLcd(LcdScreen? s)
    {
        _lcdSel = s;
        LcdEditor.IsVisible = s != null;
        if (s == null || _ctx?.Lcd is not { } lcd) return;
        foreach (var (key, b) in _lcdCards)
        {
            b.Classes.Remove("Active");
            if (key == s.Key) b.Classes.Add("Active");
        }
        var cfg = lcd.Config(s);
        _lcdLoading = true;
        try
        {
            TxtLcdEditTitle.Text = $"{s.Label} · {s.Target.Width}×{s.Target.Height}{(s.Target.Round ? " · redonda" : "")}" +
                                   (cfg.Image is string img ? $" · {Path.GetFileName(img)}" : " · sem imagem");
            Mark(BtnLcdFill, cfg.Fill);
            Mark(BtnLcdFit, !cfg.Fill);
            ChkLcdCpuT.IsChecked = cfg.CpuTemp;
            ChkLcdGpuT.IsChecked = cfg.GpuTemp;
            ChkLcdCpuL.IsChecked = cfg.CpuLoad;
            ChkLcdGpuL.IsChecked = cfg.GpuLoad;
            ChkLcdClock.IsChecked = cfg.Clock;
            SldLcdBright.Value = cfg.Brightness;
            TxtLcdBright.Text = $"{cfg.Brightness}%";
            foreach (var b in new[] { BtnLcdRot0, BtnLcdRot90, BtnLcdRot180, BtnLcdRot270 })
                Mark(b, b.Tag is string tag && tag == cfg.Rotation.ToString());
            CmbLcdTarget.IsVisible = s.Kind == "file";
            if (s.Kind == "file")
            {
                CmbLcdTarget.ItemsSource = LcdStudio.Targets.Select(t => t.Label).ToList();
                CmbLcdTarget.SelectedIndex = Array.FindIndex(LcdStudio.Targets, t => t.Key == s.Target.Key);
            }
            BtnLcdSend.IsEnabled = s.Kind != "file";
            BtnLcdSendAll.IsEnabled = lcd.Screens.Any(x => x.Kind != "file");
            ChkLcdLoop.IsChecked = lcd.LoopOn;
        }
        finally { _lcdLoading = false; }
        RenderLcdPreview();
    }

    private static void Mark(Button b, bool on)
    {
        b.Classes.Remove("Active");
        if (on) b.Classes.Add("Active");
    }

    private void RenderLcdPreview()
    {
        if (_lcdSel is not { } s || _ctx?.Lcd is not { } lcd) return;
        _lcdPreviewAt = DateTime.UtcNow;
        try
        {
            var png = lcd.PreviewPng(s);
            using var ms = new MemoryStream(png);
            var old = LcdPreview.Source as Bitmap;
            LcdPreview.Source = new Bitmap(ms);
            old?.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Debug("lcd", ex);
            TxtLcdStatus.Text = "Prévia: " + FriendlyError.Of(ex);
        }
    }

    /// <summary>Prévia ao vivo a cada 2 s com a aba aberta (os sensores mudam). Não lê hardware: usa a leitura do tique.</summary>
    private void LcdTick()
    {
        if (LcdEditor.IsVisible && DateTime.UtcNow - _lcdPreviewAt >= TimeSpan.FromSeconds(2)) RenderLcdPreview();
    }

    private void ChangeLcd(Action<LcdScreenConfig> change)
    {
        if (_lcdLoading || _lcdSel is not { } s || _ctx?.Lcd is not { } lcd) return;
        var cfg = lcd.Config(s);
        _ctx.Settings.Mutate(() => change(cfg));
        lcd.Save();
        SelectLcd(s);
    }

    private async void BtnLcdPick_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Imagem ou GIF para a tela",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Imagens") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp", "*.gif" } } },
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not string path) return;
        ChangeLcd(c => c.Image = path);
        if (_lcdSel is { } s && _ctx?.Lcd?.EnsureImage(s) is string err) TxtLcdStatus.Text = "Imagem não carregada: " + err;
    }

    private void BtnLcdClear_Click(object? sender, RoutedEventArgs e) => ChangeLcd(c => c.Image = null);

    private void LcdFit_Click(object? sender, RoutedEventArgs e) => ChangeLcd(c => c.Fill = sender == BtnLcdFill);

    private void LcdOption_Changed(object? sender, RoutedEventArgs e) => ChangeLcd(c =>
    {
        c.CpuTemp = ChkLcdCpuT.IsChecked == true;
        c.GpuTemp = ChkLcdGpuT.IsChecked == true;
        c.CpuLoad = ChkLcdCpuL.IsChecked == true;
        c.GpuLoad = ChkLcdGpuL.IsChecked == true;
        c.Clock = ChkLcdClock.IsChecked == true;
    });

    private void LcdBright_Changed(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (TxtLcdBright != null) TxtLcdBright.Text = $"{(int)e.NewValue}%";
        if (_lcdLoading || _lcdSel is not { } s || _ctx?.Lcd is not { } lcd) return;
        var cfg = lcd.Config(s);
        _ctx.Settings.Mutate(() => cfg.Brightness = (int)e.NewValue);
        lcd.Save();
    }

    private void LcdRot_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out int rot)) ChangeLcd(c => c.Rotation = rot);
    }

    private void CmbLcdTarget_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_lcdLoading || _lcdSel is not { Kind: "file" } s || CmbLcdTarget.SelectedIndex < 0) return;
        var t = LcdStudio.Targets[CmbLcdTarget.SelectedIndex];
        s.Target = t;
        if (_ctx != null)
        {
            _ctx.Settings.Mutate(() => _ctx.Settings.LcdTarget = t.Key);
            _ctx.Lcd?.Save();
        }
        SelectLcd(s);
    }

    private async void BtnLcdSend_Click(object? sender, RoutedEventArgs e)
    {
        if (_lcdSel is { Kind: not "file" } s && _ctx?.Lcd is { } lcd) await RunLcdSend(() => lcd.SendAsync(new[] { s }, staticImage: true));
    }

    private async void BtnLcdSendAll_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx?.Lcd is { } lcd) await RunLcdSend(() => lcd.SendAsync(lcd.Screens.Where(x => x.Kind != "file").ToList(), staticImage: true));
    }

    private async void BtnLcdReconnect_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx?.Lcd is not { } lcd) return;
        var screens = _lcdSel is { Kind: not "file" } sel ? new List<LcdScreen> { sel } : lcd.Screens.Where(x => x.Kind != "file").ToList();
        TxtLcdStatus.Text = "Reconectando…";
        await RunLcdSend(() => lcd.ReconnectAsync(screens));
    }

    private async Task RunLcdSend(Func<Task<string?>> send)
    {
        BtnLcdSend.IsEnabled = BtnLcdSendAll.IsEnabled = BtnLcdReconnect.IsEnabled = false;
        TxtLcdStatus.Text = "Enviando…";
        try { TxtLcdStatus.Text = await send() ?? ""; }
        catch (Exception ex)
        {
            AppLog.Warn("lcd", ex);
            TxtLcdStatus.Text = "Falhou: " + FriendlyError.Of(ex);
        }
        finally
        {
            BtnLcdReconnect.IsEnabled = true;
            if (_lcdSel != null) SelectLcd(_lcdSel);
        }
    }

    private void BtnLcdSave_Click(object? sender, RoutedEventArgs e)
    {
        if (_lcdSel is not { } s || _ctx?.Lcd is not { } lcd) return;
        try { TxtLcdStatus.Text = $"Quadro salvo em {lcd.SaveFrame(s)}."; }
        catch (Exception ex) { TxtLcdStatus.Text = "Não foi possível salvar: " + FriendlyError.Of(ex); }
    }

    private void LcdLoop_Changed(object? sender, RoutedEventArgs e)
    {
        if (_lcdLoading || _ctx?.Lcd is not { } lcd) return;
        bool on = ChkLcdLoop.IsChecked == true;
        lcd.SetLoop(on);
        TxtLcdStatus.Text = on
            ? "Atualização contínua ligada: cada tela recebe o seu conteúdo 1 vez por segundo, mesmo com o tHg na bandeja (a cada 3 s durante um jogo)."
            : "Atualização contínua desligada.";
    }
}
