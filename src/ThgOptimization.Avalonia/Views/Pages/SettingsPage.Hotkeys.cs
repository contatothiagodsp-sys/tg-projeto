using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ThgOptimization.Services;

namespace ThgOptimization.Views.Pages;

/// <summary>Configurações › Atalhos globais: um atalho por ação, gravado na hora com a tecla pressionada.</summary>
public partial class SettingsPage
{
    private readonly Dictionary<HotkeyAction, (Button Key, TextBlock Hint)> _hotkeyRows = new();
    private HotkeyAction? _capturing;
    private TopLevel? _captureRoot;

    private void BuildHotkeyRows()
    {
        if (_ctx is not { } ctx || _capturing != null) return;
        if (_hotkeyRows.Count == 0)
        {
            foreach (var a in GlobalHotkeys.All)
            {
                var keyBtn = new Button { Classes = { "Subtle" }, MinWidth = 170, HorizontalContentAlignment = HorizontalAlignment.Center };
                var action = a;
                keyBtn.Click += (_, _) => BeginCapture(action);
                var reset = new Button { Classes = { "Subtle" }, Content = "Padrão", Margin = new(8, 0, 0, 0) };
                reset.Click += (_, _) => { ctx.ResetHotkey(action); RefreshHotkeyRow(action, null); };
                var off = new Button { Classes = { "Subtle" }, Content = "Desligar", Margin = new(8, 0, 0, 0) };
                off.Click += (_, _) => { ctx.DisableHotkey(action); RefreshHotkeyRow(action, null); };
                ToolTip.SetTip(off, "Solta a combinação para outros programas.");

                var hint = new TextBlock { Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap };
                var text = new StackPanel { Spacing = 2, Margin = new(0, 0, 12, 0) };
                text.Children.Add(new TextBlock { Text = GlobalHotkeys.Title(a), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
                text.Children.Add(hint);

                var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                buttons.Children.Add(keyBtn);
                buttons.Children.Add(reset);
                buttons.Children.Add(off);
                Grid.SetColumn(buttons, 1);

                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                row.Children.Add(text);
                row.Children.Add(buttons);
                HotkeyRows.Children.Add(row);
                _hotkeyRows[a] = (keyBtn, hint);
            }
        }
        foreach (var a in GlobalHotkeys.All) RefreshHotkeyRow(a, null);
    }

    private void RefreshHotkeyRow(HotkeyAction a, string? message)
    {
        if (_ctx == null || !_hotkeyRows.TryGetValue(a, out var row)) return;
        var b = GlobalHotkeys.Get(_ctx.Settings, a);
        row.Key.Content = GlobalHotkeys.Text(b);
        bool active = _ctx.HotkeyActive(a);
        row.Hint.Text = message
            ?? (b.Disabled ? "Desligado." : active ? GlobalHotkeys.Description(a) : $"{GlobalHotkeys.Text(b)} já é usado por outro programa: este atalho não está ativo. Escolha outro.");
        UiStyle.SetTone(row.Hint, !b.Disabled && !active && message == null ? "Warn" : null);
    }

    private void BeginCapture(HotkeyAction a)
    {
        if (_ctx == null) return;
        if (_capturing is { } previous) EndCapture(previous, null);
        _capturing = a;
        _ctx.CapturingHotkey = true;
        _ctx.SuspendHotkeys(true);
        var row = _hotkeyRows[a];
        row.Key.Content = "Pressione o atalho…";
        row.Hint.Text = "Use Ctrl ou Alt com uma letra, um número ou uma tecla F, ou uma tecla F sozinha. Esc cancela.";
        _captureRoot = TopLevel.GetTopLevel(this);
        _captureRoot?.AddHandler(KeyDownEvent, CaptureKeyDown, RoutingStrategies.Tunnel);
    }

    private void CaptureKeyDown(object? sender, KeyEventArgs e)
    {
        if (_capturing is not { } a || _ctx == null) return;
        e.Handled = true;
        if (e.Key == Key.Escape) { EndCapture(a, null); return; }
        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;
        if (MainWindow.VirtualKey(e.Key) is not uint vk)
        {
            _hotkeyRows[a].Hint.Text = "Essa tecla não pode ser usada. Use uma letra, um número ou uma tecla F.";
            return;
        }
        uint mods = MainWindow.ModsFrom(e.KeyModifiers);
        if (GlobalHotkeys.Validate(mods, vk) is { } invalid)
        {
            _hotkeyRows[a].Hint.Text = invalid; // continua gravando: dá para tentar de novo sem clicar
            return;
        }
        // Volta a registrar os outros antes de testar este: o teste de conflito com outros programas é o próprio registro.
        EndCapture(a, "");
        string? error = _ctx.TryRebindHotkey(a, mods, vk);
        RefreshHotkeyRow(a, error ?? "Atalho salvo. Funciona dentro do jogo e com o tHg na bandeja.");
        if (error != null) UiStyle.SetTone(_hotkeyRows[a].Hint, "Warn");
    }

    private void EndCapture(HotkeyAction a, string? message)
    {
        _captureRoot?.RemoveHandler(KeyDownEvent, CaptureKeyDown);
        _captureRoot = null;
        _capturing = null;
        if (_ctx != null)
        {
            _ctx.CapturingHotkey = false;
            _ctx.SuspendHotkeys(false);
        }
        if (message != "") RefreshHotkeyRow(a, message);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        if (_capturing is { } a) EndCapture(a, null);
        base.OnDetachedFromVisualTree(e);
    }
}
