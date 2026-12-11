using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace ThgOptimization.Views.Pages;

/// <summary>Configurações › Atalhos globais: gravação da combinação de teclas delegando a atualização ao ViewModel.</summary>
public partial class SettingsPage
{
    private HotkeyAction? _capturing;
    private TopLevel? _captureRoot;

    private void BeginCapture(HotkeyAction a)
    {
        if (_ctx == null) return;
        if (_capturing is { } previous) EndCapture(previous, null);
        _capturing = a;
        _ctx.CapturingHotkey = true;
        _ctx.SuspendHotkeys(true);
        Settings?.BeginCaptureVisual(a);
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
            Settings?.SetHotkeyMessage(a, "Essa tecla não pode ser usada. Use uma letra, um número ou uma tecla F.");
            return;
        }
        uint mods = MainWindow.ModsFrom(e.KeyModifiers);
        if (GlobalHotkeys.Validate(mods, vk) is { } invalid)
        {
            Settings?.SetHotkeyMessage(a, invalid); // continua gravando: dá para tentar de novo sem clicar
            return;
        }
        // Volta a registrar os outros antes de testar este: o teste de conflito com outros programas é o próprio registro.
        EndCapture(a, "");
        Settings?.ApplyCapturedHotkey(a, mods, vk);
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
        if (message != "") Settings?.RefreshHotkey(a, message);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        if (_capturing is { } a) EndCapture(a, null);
        base.OnDetachedFromVisualTree(e);
    }
}
