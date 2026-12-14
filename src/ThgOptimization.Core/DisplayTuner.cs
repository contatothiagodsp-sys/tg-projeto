using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace ThgOptimization;

/// <summary>Um monitor ligado à área de trabalho: taxa de atualização atual e a maior que ele aceita nesta resolução.</summary>
public sealed record DisplayState(string Device, string Monitor, string Adapter, bool Primary,
                                  int Width, int Height, int CurrentHz, int MaxHz)
{
    public bool BelowMax => MaxHz > CurrentHz + 1; // 59/60 Hz e 143/144 Hz contam como iguais
    public string Label => $"{(Monitor.Length > 0 ? Monitor : Device)} ({Width}×{Height})";
}

/// <summary>
/// Monitores e taxa de atualização (Hz). O erro mais comum em PC gamer: monitor de 144/165/240 Hz rodando em 60 Hz
/// porque ninguém mudou a configuração do Windows. Usa EnumDisplaySettings/ChangeDisplaySettingsEx, que só listam modos
/// que o monitor e o cabo aceitam.
/// </summary>
public static class DisplayTuner
{
    internal interface IDisplayBackend
    {
        List<DisplayState> List();
        int? ReadCurrentHz(string device);
        int? ReadRegistryHz(string device);
        (bool Ok, string Message) SetRefresh(string device, int hz, bool persistRegistry);
    }

    internal sealed record SessionDisplayResult(IReadOnlyList<string> AppliedLabels, IReadOnlyList<string> Failures);

    internal static IDisplayBackend Win32DisplayBackendInstance => Win32DisplayBackend.Instance;

    private sealed class Win32DisplayBackend : IDisplayBackend
    {
        public static readonly Win32DisplayBackend Instance = new();

        public unsafe List<DisplayState> List()
        {
            var result = new List<DisplayState>();
            var dd = new DISPLAY_DEVICEW { cb = (uint)sizeof(DISPLAY_DEVICEW) };
            for (uint i = 0; PInvoke.EnumDisplayDevices((string?)null, i, ref dd, 0); i++, dd.cb = (uint)sizeof(DISPLAY_DEVICEW))
            {
                if ((dd.StateFlags & DISPLAY_DEVICE_STATE_FLAGS.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0) continue;
                string device = Str(dd.DeviceName.AsSpan()), adapter = Str(dd.DeviceString.AsSpan());
                bool primary = (dd.StateFlags & DISPLAY_DEVICE_STATE_FLAGS.DISPLAY_DEVICE_PRIMARY_DEVICE) != 0;

                var mon = new DISPLAY_DEVICEW { cb = (uint)sizeof(DISPLAY_DEVICEW) };
                string monitor = PInvoke.EnumDisplayDevices(device, 0, ref mon, 0) ? Str(mon.DeviceString.AsSpan()) : "";
                if (monitor is "Generic PnP Monitor" or "Monitor PnP genérico") monitor = "";

                var cur = NewMode();
                if (!PInvoke.EnumDisplaySettings(device, ENUM_DISPLAY_SETTINGS_MODE.ENUM_CURRENT_SETTINGS, ref cur)) continue;

                int max = (int)cur.dmDisplayFrequency;
                var m = NewMode();
                for (int n = 0; PInvoke.EnumDisplaySettings(device, (ENUM_DISPLAY_SETTINGS_MODE)n, ref m); n++, m = NewMode())
                {
                    if (m.dmPelsWidth != cur.dmPelsWidth || m.dmPelsHeight != cur.dmPelsHeight) continue;
                    if (m.dmBitsPerPel != cur.dmBitsPerPel || (m.dmDisplayFlags & Interlaced) != 0) continue;
                    max = Math.Max(max, (int)m.dmDisplayFrequency);
                }
                result.Add(new DisplayState(device, monitor, adapter, primary, (int)cur.dmPelsWidth, (int)cur.dmPelsHeight,
                                            (int)cur.dmDisplayFrequency, max));
            }
            return result.OrderByDescending(d => d.Primary).ToList();
        }

        public unsafe int? ReadCurrentHz(string device)
        {
            var cur = NewMode();
            return PInvoke.EnumDisplaySettings(device, ENUM_DISPLAY_SETTINGS_MODE.ENUM_CURRENT_SETTINGS, ref cur)
                ? (int)cur.dmDisplayFrequency
                : null;
        }

        public unsafe int? ReadRegistryHz(string device)
        {
            var reg = NewMode();
            return PInvoke.EnumDisplaySettings(device, ENUM_DISPLAY_SETTINGS_MODE.ENUM_REGISTRY_SETTINGS, ref reg)
                ? (int)reg.dmDisplayFrequency
                : null;
        }

        public unsafe (bool Ok, string Message) SetRefresh(string device, int hz, bool persistRegistry)
        {
            uint flags = persistRegistry ? CdsUpdateRegistry : CdsTransient;
            var dm = NewMode();
            if (!PInvoke.EnumDisplaySettings(device, ENUM_DISPLAY_SETTINGS_MODE.ENUM_CURRENT_SETTINGS, ref dm))
                return (false, "Não foi possível ler o modo atual do monitor.");
            dm.dmDisplayFrequency = (uint)hz;
            dm.dmFields = DEVMODE_FIELD_FLAGS.DM_DISPLAYFREQUENCY;

            fixed (char* pDevice = device)
            {
                int test = (int)PInvoke.ChangeDisplaySettingsEx(pDevice, &dm, HWND.Null, CDS_TYPE.CDS_TEST, null);
                if (test != 0) return (false, $"O monitor não aceitou {hz} Hz (código {test}).");
                int r = (int)PInvoke.ChangeDisplaySettingsEx(pDevice, &dm, HWND.Null, (CDS_TYPE)flags, null);
                return r switch
                {
                    0 => (true, ""),
                    1 => (true, $"{hz} Hz gravado; vale depois de reiniciar."),
                    _ => (false, $"O Windows recusou {hz} Hz (código {r})."),
                };
            }
        }
    }

    public static List<DisplayState> List() => Win32DisplayBackend.Instance.List();

    /// <summary>
    /// Volta a taxa de atualização guardada antes de o app mudar de forma permanente. A cópia só sai após releitura confirmada;
    /// com o monitor desligado, recusando ou com valor inválido, ela fica para a próxima tentativa.
    /// </summary>
    public static void RestoreAll(AppSettings s) => RestoreAllCore(s, Win32DisplayBackend.Instance);

    internal static void RestoreAllCore(AppSettings s, IDisplayBackend backend, Action? save = null)
    {
        bool changed = false;
        foreach (var (key, prev) in s.Read(x => x.TweakBackup.Where(kv => kv.Key.StartsWith("display.", StringComparison.Ordinal)).ToList()))
        {
            string device = key["display.".Length..];
            if (int.TryParse(prev, out int hz) && backend.SetRefresh(device, hz, persistRegistry: true).Ok && VerifyRefresh(device, hz, backend))
            {
                lock (AppSettings.SaveLock)
                    s.TweakBackup.Remove(key);
                changed = true;
            }
        }
        if (changed) (save ?? s.Save)();
    }

    private static bool VerifyRefresh(string device, int expectedHz, IDisplayBackend backend) =>
        backend.ReadCurrentHz(device) == expectedHz || backend.ReadRegistryHz(device) == expectedHz;

    /// <summary>Aplica uma taxa de atualização temporariamente com janela de confirmação de 15 s: reverte para <paramref name="previousHz"/> se o usuário não confirmar.</summary>
    public static Task<(bool Ok, string Message)> ApplyWithConfirmAsync(
        string device, int newHz, int previousHz, AppSettings s, Func<int, Task<bool>> confirmAsync, int timeoutSeconds = 15) =>
        ApplyWithConfirmCoreAsync(device, newHz, previousHz, s, confirmAsync, Win32DisplayBackend.Instance, TimeProvider.System, timeoutSeconds);

    internal static async Task<(bool Ok, string Message)> ApplyWithConfirmCoreAsync(
        string device,
        int newHz,
        int previousHz,
        AppSettings s,
        Func<int, Task<bool>> confirmAsync,
        IDisplayBackend backend,
        TimeProvider? timeProvider = null,
        int timeoutSeconds = 15,
        Action? save = null)
    {
        var (ok, msg) = backend.SetRefresh(device, newHz, persistRegistry: false);
        if (!ok) return (false, msg);

        int clampedTimeout = Math.Clamp(timeoutSeconds, 5, 30);
        var tp = timeProvider ?? TimeProvider.System;
        using var timeoutCts = new CancellationTokenSource();
        using var timer = tp.CreateTimer(
            static state => ((CancellationTokenSource)state!).Cancel(),
            timeoutCts,
            TimeSpan.FromSeconds(clampedTimeout),
            Timeout.InfiniteTimeSpan);

        bool confirmed = false;
        bool timedOut = false;
        try
        {
            var confirmTask = confirmAsync(clampedTimeout);
            _ = confirmTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            var delayTask = Task.Delay(Timeout.InfiniteTimeSpan, timeoutCts.Token);
            var winner = await Task.WhenAny(confirmTask, delayTask).ConfigureAwait(false);
            if (winner == confirmTask)
                confirmed = await confirmTask.ConfigureAwait(false);
            else
                timedOut = true;
        }
        catch
        {
            confirmed = false;
        }

        if (!confirmed)
        {
            var (revOk, revMsg) = backend.SetRefresh(device, previousHz, persistRegistry: false);
            bool verified = revOk && backend.ReadCurrentHz(device) == previousHz;
            if (verified)
            {
                return (false, timedOut
                    ? $"Taxa de {newHz} Hz revertida para {previousHz} Hz após {clampedTimeout} s sem confirmação."
                    : $"Taxa de {newHz} Hz revertida para {previousHz} Hz.");
            }

            string reason = !string.IsNullOrWhiteSpace(revMsg) ? revMsg : "a releitura não confirmou o retorno";
            return (false, $"Não foi possível voltar para {previousHz} Hz ({reason}). Confira as configurações de vídeo.");
        }

        return CommitCurrentCore(device, newHz, previousHz, s, backend, save);
    }

    /// <summary>Aplica uma taxa de atualização temporariamente (sem gravar no Registro), útil para pré-visualização com confirmação.</summary>
    public static (bool Ok, string Message) ApplyTransient(string device, int hz) =>
        Win32DisplayBackend.Instance.SetRefresh(device, hz, persistRegistry: false);

    /// <summary>Grava a taxa de atualização atual no Registro do Windows e registra o backup caso ainda não exista.</summary>
    public static (bool Ok, string Message) CommitCurrent(string device, int hz, int previousHz, AppSettings s) =>
        CommitCurrentCore(device, hz, previousHz, s, Win32DisplayBackend.Instance);

    internal static (bool Ok, string Message) CommitCurrentCore(
        string device, int hz, int previousHz, AppSettings s, IDisplayBackend backend, Action? save = null)
    {
        Action persist = save ?? s.Save;
        string bk = $"display.{device}";
        bool addedBackup = false;
        lock (AppSettings.SaveLock)
        {
            if (!s.TweakBackup.ContainsKey(bk))
            {
                s.TweakBackup[bk] = previousHz.ToString();
                addedBackup = true;
            }
        }
        if (addedBackup)
        {
            try { persist(); }
            catch (Exception ex)
            {
                lock (AppSettings.SaveLock) s.TweakBackup.Remove(bk);
                _ = backend.SetRefresh(device, previousHz, persistRegistry: false);
                return (false, "Não foi possível gravar a cópia do monitor: " + ex.Message);
            }
        }

        var (ok, msg) = backend.SetRefresh(device, hz, persistRegistry: true);
        if (!ok)
        {
            var (revOk, revMsg) = backend.SetRefresh(device, previousHz, persistRegistry: false);
            bool reverted = revOk && backend.ReadCurrentHz(device) == previousHz;
            if (reverted && addedBackup)
            {
                lock (AppSettings.SaveLock) s.TweakBackup.Remove(bk);
                try { persist(); } catch (Exception ex) { Infrastructure.AppLog.Warn("monitor", ex); }
            }
            if (!reverted)
            {
                string reason = !string.IsNullOrWhiteSpace(revMsg) ? revMsg : "a releitura não confirmou o retorno";
                return (false, $"{msg} Além disso, não foi possível voltar para {previousHz} Hz ({reason}).");
            }
            return (false, msg);
        }

        return (true, msg);
    }

    /// <summary>Aplica a maior taxa de atualização de forma TEMPORÁRIA para uma sessão de jogo (sem gravar no Registro).</summary>
    internal static SessionDisplayResult ApplySessionRefresh(AppSettings s, IDisplayBackend? backend = null, Action? save = null)
    {
        var io = backend ?? Win32DisplayBackend.Instance;
        Action persist = save ?? s.Save;
        var applied = new List<string>();
        var failures = new List<string>();

        foreach (var d in io.List().Where(d => d.BelowMax))
        {
            bool added = false;
            lock (AppSettings.SaveLock)
            {
                if (!s.GameModePrevRefresh.ContainsKey(d.Device))
                {
                    s.GameModePrevRefresh[d.Device] = d.CurrentHz;
                    added = true;
                }
            }
            if (added)
            {
                try { persist(); }
                catch (Exception ex)
                {
                    lock (AppSettings.SaveLock) s.GameModePrevRefresh.Remove(d.Device);
                    failures.Add($"Monitor {d.Label}: falha ao salvar taxa anterior ({ex.Message}).");
                    continue;
                }
            }

            var (ok, msg) = io.SetRefresh(d.Device, d.MaxHz, persistRegistry: false);
            if (ok)
            {
                applied.Add($"monitor em {d.MaxHz} Hz");
            }
            else
            {
                if (added)
                {
                    lock (AppSettings.SaveLock) s.GameModePrevRefresh.Remove(d.Device);
                    try { persist(); } catch (Exception ex) { Infrastructure.AppLog.Warn("modo jogo", ex); }
                }
                failures.Add($"Monitor {d.Label}: {msg}");
            }
        }

        return new SessionDisplayResult(applied, failures);
    }

    /// <summary>Reverte todas as taxas temporárias aplicadas pela sessão do Modo Jogo e só limpa cada pendência após releitura.</summary>
    internal static IReadOnlyList<string> RestoreSessionRefresh(AppSettings s, IDisplayBackend? backend = null, Action? save = null)
    {
        var pending = s.Read(x => x.GameModePrevRefresh.ToList());
        if (pending.Count == 0) return Array.Empty<string>();

        var io = backend ?? Win32DisplayBackend.Instance;
        Action persist = save ?? s.Save;
        var failures = new List<string>();
        bool changed = false;

        foreach (var (device, prevHz) in pending)
        {
            var (ok, msg) = io.SetRefresh(device, prevHz, persistRegistry: false);
            bool verified = ok && io.ReadCurrentHz(device) == prevHz;
            if (verified)
            {
                lock (AppSettings.SaveLock)
                    s.GameModePrevRefresh.Remove(device);
                changed = true;
            }
            else
            {
                string detail = !string.IsNullOrWhiteSpace(msg) ? msg : "a releitura não confirmou o retorno";
                failures.Add($"Monitor {device} não voltou para {prevHz} Hz ({detail}).");
            }
        }

        if (changed) persist();
        return failures;
    }

    private static unsafe DEVMODEW NewMode() => new() { dmSize = (ushort)sizeof(DEVMODEW) };

    private static string Str(ReadOnlySpan<char> span)
    {
        int nul = span.IndexOf('\0');
        return new string(nul >= 0 ? span[..nul] : span);
    }

    // ------------------------------------------------------------------ Win32

    private const uint Interlaced = 0x2;
    private const uint CdsTransient = 0, CdsUpdateRegistry = 0x1;
}
