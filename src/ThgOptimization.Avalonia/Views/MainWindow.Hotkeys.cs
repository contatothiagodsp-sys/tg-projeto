using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Views;

/// <summary>
/// Atalhos globais (voltaram na 3.2: a troca para Avalonia na 3.0 deixou de registrar o Ctrl+Shift+O do overlay e o atalho de
/// captura). RegisterHotKey na janela principal: o Windows entrega o WM_HOTKEY com o jogo em primeiro plano e com a janela
/// escondida na bandeja, porque esconder não destrói o HWND.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<HotkeyAction, bool> _hotkeyActive = new();
    private readonly Dictionary<HotkeyAction, (NativeMenuItem Item, string Text)> _trayItems = new();
    private int _measuring;


    /// <summary>Registra todos os atalhos salvos. Um atalho que outro programa já usa fica inativo (e a tela diz isso).</summary>
    private void RegisterAllHotkeys()
    {
        if (!OperatingSystem.IsWindows() || _hwnd == IntPtr.Zero) return;
        foreach (var a in GlobalHotkeys.All) RegisterHotkey(a);
        LogInactiveHotkeys();
    }

    private void LogInactiveHotkeys()
    {
        var off = InactiveEnabledHotkeys();
        if (off.Count > 0)
            AppLog.Info("atalhos", "em uso por outro programa: " + string.Join(", ", off.Select(a => GlobalHotkeys.Text(GlobalHotkeys.Get(_settings, a)))));
    }

    private List<HotkeyAction> InactiveEnabledHotkeys() =>
        GlobalHotkeys.All.Where(a => !_hotkeyActive.GetValueOrDefault(a) && !GlobalHotkeys.Get(_settings, a).Disabled).ToList();

    /// <summary>Mensagem para o usuário quando atalhos configurados não puderam ser registrados, ou null se todos valem.</summary>
    internal static string? UnavailableHotkeysMessage(IEnumerable<HotkeyAction> inactive, AppSettings settings)
    {
        var items = inactive.Select(a => (Action: a, Binding: GlobalHotkeys.Get(settings, a))).ToList();
        if (items.Count == 0) return null;
        var names = string.Join(", ", items.Select(x => $"{GlobalHotkeys.Title(x.Action)} ({GlobalHotkeys.Text(x.Binding)})"));
        return $"O atalho {names} já é usado por outro programa e ficou inativo. Escolha outro em Configurações › Atalhos.";
    }

    /// <summary>
    /// A interface viva é a dona única do atalho do overlay (decisão do achado A-017). Avisa o agente para soltar o
    /// Ctrl+Shift+O fixo, tenta registrar de novo o atalho configurado (o primeiro registro pode ter falhado se o
    /// agente subiu antes) e, se ainda não der, avisa o usuário.
    /// </summary>
    private async Task ClaimOverlayHotkeyOwnershipAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows() || ct.IsCancellationRequested || _exiting) return;
        if (AgentClient.IsPipePresent())
        {
            try
            {
                await AgentClient.SetOverlayHotkeyOwnerAsync(true, timeoutMs: 600).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { if (!ct.IsCancellationRequested && !_exiting) AppLog.Debug("atalhos", ex); }
            ct.ThrowIfCancellationRequested();
            if (_exiting) return;
            // O agente aplica o desregistro na thread do overlay (mensagem): tenta algumas vezes até pegar o atalho.
            for (int i = 0; i < 10 && _hwnd != IntPtr.Zero && !_exiting; i++)
            {
                ct.ThrowIfCancellationRequested();
                RegisterHotkey(HotkeyAction.Overlay);
                if (_hotkeyActive.GetValueOrDefault(HotkeyAction.Overlay) || GlobalHotkeys.Get(_settings, HotkeyAction.Overlay).Disabled) break;
                await Task.Delay(80, ct).ConfigureAwait(true);
            }
        }
        ct.ThrowIfCancellationRequested();
        if (_exiting) return;
        if (UnavailableHotkeysMessage(InactiveEnabledHotkeys(), _settings) is { } warning)
            ShowToast("Atalho global indisponível", warning);
    }

    /// <summary>Ao sair, devolve o atalho do overlay ao agente (que passa a registrar o Ctrl+Shift+O fixo).</summary>
    private static void ReleaseOverlayHotkeyOwnershipBestEffort()
    {
        if (!AgentClient.IsPipePresent()) return;
        try
        {
            Task.Run(() => AgentClient.SetOverlayHotkeyOwnerAsync(false, timeoutMs: 250)).Wait(TimeSpan.FromMilliseconds(400));
        }
        catch (Exception ex) { AppLog.Debug("atalhos", ex); }
    }

    private bool RegisterHotkey(HotkeyAction a)
    {
        if (_hwnd == IntPtr.Zero) return false;
        UnregisterHotKey(_hwnd, GlobalHotkeys.Id(a));
        var b = GlobalHotkeys.Get(_settings, a);
        bool ok = !b.Disabled && RegisterHotKey(_hwnd, GlobalHotkeys.Id(a), b.Mods | GlobalHotkeys.ModNoRepeat, b.Vk);
        _hotkeyActive[a] = ok;
        RefreshTrayLabel(a);
        return ok;
    }

    private void UnregisterAllHotkeys()
    {
        if (_hwnd == IntPtr.Zero) return;
        foreach (var a in GlobalHotkeys.All)
            try { UnregisterHotKey(_hwnd, GlobalHotkeys.Id(a)); } catch (Exception ex) { AppLog.Debug("atalhos", ex); }
    }

    internal bool IsHotkeyActive(HotkeyAction a) => _hotkeyActive.GetValueOrDefault(a);

    /// <summary>Troca o atalho. Devolve o motivo da recusa, ou null se ficou valendo (e salvo).</summary>
    internal string? TryRebindHotkey(HotkeyAction a, uint mods, uint vk)
    {
        if (GlobalHotkeys.Validate(mods, vk) is { } invalid) return invalid;
        if (GlobalHotkeys.ConflictWith(_settings, a, mods, vk) is { } other)
            return $"{GlobalHotkeys.Text(mods, vk)} já é o atalho de \"{GlobalHotkeys.Title(other)}\".";

        var old = GlobalHotkeys.Get(_settings, a);
        GlobalHotkeys.Set(_settings, a, mods, vk);
        if (_hwnd != IntPtr.Zero && !RegisterHotkey(a))
        {
            if (old.Disabled) GlobalHotkeys.Disable(_settings, a); else GlobalHotkeys.Set(_settings, a, old.Mods, old.Vk);
            RegisterHotkey(a);
            return $"{GlobalHotkeys.Text(mods, vk)} já é usado por outro programa. Escolha outro.";
        }
        _settings.Save();
        return null;
    }

    internal void ResetHotkey(HotkeyAction a)
    {
        GlobalHotkeys.Reset(_settings, a);
        RegisterHotkey(a);
        _settings.Save();
    }

    internal void DisableHotkey(HotkeyAction a)
    {
        GlobalHotkeys.Disable(_settings, a);
        RegisterHotkey(a);
        _settings.Save();
    }

    /// <summary>Item do menu da bandeja que mostra o atalho ao lado do nome.</summary>
    internal void AttachTrayItem(HotkeyAction a, NativeMenuItem item, string text)
    {
        _trayItems[a] = (item, text);
        RefreshTrayLabel(a);
    }

    private void RefreshTrayLabel(HotkeyAction a)
    {
        if (!_trayItems.TryGetValue(a, out var t)) return;
        var b = GlobalHotkeys.Get(_settings, a);
        t.Item.Header = _hotkeyActive.GetValueOrDefault(a) ? $"{t.Text}    {GlobalHotkeys.Text(b)}" : t.Text;
    }

    private void OnHotkey(HotkeyAction a)
    {
        switch (a)
        {
            case HotkeyAction.Overlay: ToggleOverlayFromTray(); break;
            case HotkeyAction.Boost: _ = ToggleBoostAsync(); break;
            case HotkeyAction.PurgeRam: PurgeRamFromTray(); break;
            case HotkeyAction.ShowWindow: ToggleWindowVisibility(); break;
            case HotkeyAction.Measure: _ = MeasureForegroundAsync(); break;
        }
    }

    private void ToggleWindowVisibility()
    {
        bool shown = IsVisible && WindowState != WindowState.Minimized && IsActive;
        if (shown && TrayAvailable) Hide();
        else if (shown) WindowState = WindowState.Minimized;
        else ShowFromTray();
    }

    /// <summary>
    /// Mede 30 s do jogo aberto (o do GAME BOOST, ou a janela em primeiro plano). Bipe curto no início, dois no fim, um grave
    /// se não deu para medir: em tela cheia exclusiva o toast não aparece.
    /// </summary>
    internal async Task MeasureForegroundAsync()
    {
        if (Interlocked.Exchange(ref _measuring, 1) == 1)
        {
            ShowToast("Medição em andamento", "Espere a medição atual terminar.");
            return;
        }
        try
        {
            int? pid = _ctx.GameMode?.ActiveGamePid ?? ForegroundPid();
            if (pid is not int p)
            {
                Beep(BeepKind.Fail);
                ShowToast("Medir jogo", "Nenhum jogo em primeiro plano para medir.");
                return;
            }
            Beep(BeepKind.Start);
            ShowToast("Medindo 30 s", "O tHg está gravando os frames do jogo. Continue jogando normalmente.");
            await PresentMonTool.EnsureAsync(CancellationToken.None);
            var summary = await PresentMonTool.CaptureAsync(p, TimeSpan.FromSeconds(30), null, CancellationToken.None);
            if (summary == null)
            {
                Beep(BeepKind.Fail);
                ShowToast("Medir jogo", "Nenhum frame capturado: o programa em primeiro plano não estava desenhando na tela.");
                return;
            }
            _ctx.LastCapture = summary;
            Beep(BeepKind.Done);
            ShowToast("Medição concluída", Pages.GamesPage.DescribeCapture(summary));
            if (PageHost.Content is Pages.ILazyPage lp) lp.OnActivated();
        }
        catch (Exception ex)
        {
            AppLog.Warn("presentmon", ex);
            Beep(BeepKind.Fail);
            ShowToast("Medir jogo", FriendlyError.Of(ex));
        }
        finally { Interlocked.Exchange(ref _measuring, 0); }
    }

    private static int? ForegroundPid()
    {
        if (!OperatingSystem.IsWindows()) return null;
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return null;
        GetWindowThreadProcessId(fg, out uint pid);
        return pid == 0 || pid == Environment.ProcessId ? null : (int)pid;
    }

    private enum BeepKind { Start, Done, Fail }

    private static void Beep(BeepKind kind)
    {
        if (!OperatingSystem.IsWindows()) return;
        _ = Task.Run(() =>
        {
            try
            {
                switch (kind)
                {
                    case BeepKind.Start: Console.Beep(880, 120); break;
                    case BeepKind.Done: Console.Beep(988, 90); Thread.Sleep(60); Console.Beep(1319, 120); break;
                    default: Console.Beep(330, 250); break;
                }
            }
            catch (Exception ex) { AppLog.Debug("atalhos", ex); }
        });
    }

    /// <summary>Atalhos dentro da janela: Ctrl+1 a Ctrl+7 trocam de área (na ordem do menu lateral).</summary>
    private static readonly string[] AreaOrder = { "Dash", "Games", "Optimize", "Hardware", "Bench", "Peripherals", "Settings" };

    internal static string? AreaForShortcut(Key key, KeyModifiers mods)
    {
        if (mods != KeyModifiers.Control) return null;
        int n = key is >= Key.D1 and <= Key.D7 ? key - Key.D1 : key is >= Key.NumPad1 and <= Key.NumPad7 ? key - Key.NumPad1 : -1;
        return n >= 0 ? AreaOrder[n] : null;
    }

    /// <summary>Tecla do Avalonia para o código virtual do Win32. Null para as que não viram atalho.</summary>
    internal static uint? VirtualKey(Key key) => key switch
    {
        >= Key.A and <= Key.Z => (uint)(0x41 + (key - Key.A)),
        >= Key.D0 and <= Key.D9 => (uint)(0x30 + (key - Key.D0)),
        >= Key.NumPad0 and <= Key.NumPad9 => (uint)(0x60 + (key - Key.NumPad0)),
        >= Key.F1 and <= Key.F24 => (uint)(0x70 + (key - Key.F1)),
        Key.Insert => 0x2D,
        Key.Delete => 0x2E,
        Key.Home => 0x24,
        Key.End => 0x23,
        Key.PageUp => 0x21,
        Key.PageDown => 0x22,
        Key.Pause => 0x13,
        Key.Scroll => 0x91,
        Key.OemTilde => 0xC0,
        _ => null,
    };

    internal static uint ModsFrom(KeyModifiers m) =>
        (m.HasFlag(KeyModifiers.Control) ? GlobalHotkeys.ModCtrl : 0) |
        (m.HasFlag(KeyModifiers.Alt) ? GlobalHotkeys.ModAlt : 0) |
        (m.HasFlag(KeyModifiers.Shift) ? GlobalHotkeys.ModShift : 0) |
        (m.HasFlag(KeyModifiers.Meta) ? GlobalHotkeys.ModWin : 0);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
