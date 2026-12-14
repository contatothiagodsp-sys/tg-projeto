using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;

namespace ThgOptimization;

/// <summary>
/// HDR por monitor (a mesma chave de Configurações → Vídeo → "Usar HDR", pela API DisplayConfig) e proteções para telas
/// OLED: esconder a barra de tarefas (imagem parada é o que marca OLED) e desligar a tela depois de alguns minutos sem uso.
/// Tudo reversível: o estado de antes fica em TweakBackup ("oled.").
/// </summary>
public static unsafe class DisplayExtras
{
    public sealed record HdrDisplay(uint AdapterLow, int AdapterHigh, uint TargetId, bool Supported, bool Enabled);

    private const int PathSize = 72, ModeSize = 64;

    public static List<HdrDisplay> HdrDisplays()
    {
        var list = new List<HdrDisplay>();
        if (PInvoke.GetDisplayConfigBufferSizes(QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) != WIN32_ERROR.ERROR_SUCCESS || np == 0) return list;
        var paths = new byte[np * PathSize];
        var modes = new byte[nm * ModeSize];
        fixed (byte* pPaths = paths, pModes = modes)
        {
            if (PInvoke.QueryDisplayConfig(QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, &np, (DISPLAYCONFIG_PATH_INFO*)pPaths, &nm, (DISPLAYCONFIG_MODE_INFO*)pModes, null) != WIN32_ERROR.ERROR_SUCCESS)
                return list;
        }
        for (int i = 0; i < np; i++)
        {
            int o = i * PathSize + 20; // targetInfo: LUID adapterId (8) + id (4)
            uint low = BitConverter.ToUInt32(paths, o);
            int high = BitConverter.ToInt32(paths, o + 4);
            uint id = BitConverter.ToUInt32(paths, o + 8);
            var info = new byte[32];
            Header(info, 9 /* GET_ADVANCED_COLOR_INFO */, 32, low, high, id);
            fixed (byte* pInfo = info)
                if (PInvoke.DisplayConfigGetDeviceInfo((DISPLAYCONFIG_DEVICE_INFO_HEADER*)pInfo) != 0) continue;
            uint v = BitConverter.ToUInt32(info, 20);
            bool supported = (v & 1) != 0, enabled = (v & 2) != 0, forceDisabled = (v & 8) != 0;
            list.Add(new HdrDisplay(low, high, id, supported && !forceDisabled, enabled));
        }
        return list;
    }

    /// <summary>Liga/desliga o HDR em todos os monitores compatíveis. Devolve quantos mudaram.</summary>
    public static int SetHdr(bool on)
    {
        int n = 0;
        foreach (var d in HdrDisplays().Where(d => d.Supported && d.Enabled != on))
        {
            var set = new byte[24];
            Header(set, 10 /* SET_ADVANCED_COLOR_STATE */, 24, d.AdapterLow, d.AdapterHigh, d.TargetId);
            BitConverter.GetBytes(on ? 1u : 0u).CopyTo(set, 20);
            fixed (byte* pSet = set)
                if (PInvoke.DisplayConfigSetDeviceInfo((DISPLAYCONFIG_DEVICE_INFO_HEADER*)pSet) == 0) n++;
        }
        return n;
    }

    private static void Header(byte[] b, int type, int size, uint low, int high, uint id)
    {
        BitConverter.GetBytes(type).CopyTo(b, 0);
        BitConverter.GetBytes(size).CopyTo(b, 4);
        BitConverter.GetBytes(low).CopyTo(b, 8);
        BitConverter.GetBytes(high).CopyTo(b, 12);
        BitConverter.GetBytes(id).CopyTo(b, 16);
    }

    // ------------------------------------------------------------------ OLED: barra de tarefas escondida

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge; public int l, t, r, b; public IntPtr lParam; }

    internal interface IOledPowerStore
    {
        string? ActiveScheme();
        int? ReadScreenOffSeconds(string schemeGuid);
        bool WriteScreenOffSeconds(string schemeGuid, uint seconds);
        bool ReadTaskbarAutoHide();
        void WriteTaskbarAutoHide(bool on);
    }

    private sealed class RealOledPowerStore : IOledPowerStore
    {
        public static readonly RealOledPowerStore Instance = new();

        public string? ActiveScheme() => PowerPlan.Active();

        public int? ReadScreenOffSeconds(string schemeGuid)
        {
            if (!Guid.TryParse(schemeGuid, out var g)) return null;
            string guid = g.ToString("D");
            if (Infrastructure.PowerApi.ReadAc(guid, SubVideo, VideoIdle) is int seconds && seconds >= 0) return seconds;
            var (_, o) = SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("powercfg.exe"), $"/qh {guid} {SubVideo} {VideoIdle}", 10_000);
            var hex = System.Text.RegularExpressions.Regex.Matches(o, @"0x([0-9a-fA-F]{8})");
            return hex.Count >= 2 ? Convert.ToInt32(hex[^2].Groups[1].Value, 16) : null;
        }

        public bool WriteScreenOffSeconds(string schemeGuid, uint seconds)
        {
            if (!Guid.TryParse(schemeGuid, out var g)) return false;
            string guid = g.ToString("D");
            if (Infrastructure.PowerApi.WriteAc(guid, SubVideo, VideoIdle, seconds))
                return true;
            string pcfg = Infrastructure.ProcessRunner.SystemTool("powercfg.exe");
            var (c, _) = SecurityAudit.Run(pcfg, $"/setacvalueindex {guid} {SubVideo} {VideoIdle} {seconds}", 10_000);
            if (c != 0) return false;
            if (string.Equals(guid, ActiveScheme(), StringComparison.OrdinalIgnoreCase))
                SecurityAudit.Run(pcfg, "/setactive scheme_current", 10_000);
            return true;
        }

        public bool ReadTaskbarAutoHide()
        {
            var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = (nint)PInvoke.FindWindow("Shell_TrayWnd", null).Value };
            return ((long)SHAppBarMessage(4 /* GETSTATE */, ref d) & 1) != 0;
        }

        public void WriteTaskbarAutoHide(bool on)
        {
            var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = (nint)PInvoke.FindWindow("Shell_TrayWnd", null).Value, lParam = (IntPtr)(on ? 1 /* ABS_AUTOHIDE */ : 0) };
            SHAppBarMessage(10 /* SETSTATE */, ref d);
        }
    }

    public static bool TaskbarAutoHide => RealOledPowerStore.Instance.ReadTaskbarAutoHide();

    public static void SetTaskbarAutoHide(bool on, AppSettings s)
    {
        if (!s.TweakBackup.ContainsKey("oled.autohide"))
        {
            s.TweakBackup["oled.autohide"] = TaskbarAutoHide ? "1" : "0";
            s.Save(); // a cópia vai para o disco antes de mudar
        }
        RealOledPowerStore.Instance.WriteTaskbarAutoHide(on);
    }

    // ------------------------------------------------------------------ OLED: desligar a tela sem uso

    private const string SubVideo = "7516b95f-f776-4464-8c53-06167f40cc99", VideoIdle = "3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e";

    /// <summary>Minutos até desligar a tela (na tomada), ou 0 = nunca.</summary>
    public static int ScreenOffMinutes()
    {
        if (RealOledPowerStore.Instance.ActiveScheme() is string scheme
            && RealOledPowerStore.Instance.ReadScreenOffSeconds(scheme) is int seconds
            && seconds >= 0)
            return seconds / 60;
        return -1;
    }

    public static void SetScreenOff(int minutes, AppSettings s) =>
        _ = SetScreenOffCore(minutes, s, RealOledPowerStore.Instance);

    internal static bool IsLegacyScreenOffBackup(string? value) =>
        value != null && int.TryParse(value, out int min) && min >= 0;

    internal static string? DescribeOledScreenOffBackup(string? value)
    {
        if (TryParseV2ScreenOff(value, out string schemeGuid, out uint seconds))
            return $"Plano {schemeGuid} · {seconds} s";
        if (IsLegacyScreenOffBackup(value))
            return $"Precisão limitada (registro legado em minutos: {value} min, sem GUID do plano original)";
        return null;
    }

    private static bool TryParseV2ScreenOff(string? value, out string schemeGuid, out uint seconds)
    {
        schemeGuid = "";
        seconds = 0;
        if (value == null) return false;
        var parts = value.Split('|');
        if (parts.Length != 3 || !string.Equals(parts[0], "v2", StringComparison.Ordinal)) return false;
        if (!Guid.TryParse(parts[1], out var g)) return false;
        if (!uint.TryParse(parts[2], out seconds)) return false;
        schemeGuid = g.ToString("D");
        return true;
    }

    internal static string SetScreenOffCore(int minutes, AppSettings s, IOledPowerStore store, Action? save = null)
    {
        string? schemeRaw = store.ActiveScheme();
        if (!Guid.TryParse(schemeRaw, out var schemeGuid))
            return "Não foi possível identificar o plano de energia ativo antes da alteração.";
        string scheme = schemeGuid.ToString("D");

        if (!s.Read(x => x.TweakBackup.ContainsKey("oled.screenoff")))
        {
            int? curSec = store.ReadScreenOffSeconds(scheme);
            if (curSec is not int sec || sec < 0)
                return "Não foi possível ler o tempo atual de desligamento da tela antes da alteração.";

            string backupVal = $"v2|{scheme}|{sec}";
            lock (AppSettings.SaveLock)
                s.TweakBackup["oled.screenoff"] = backupVal;

            try
            {
                (save ?? s.Save)();
            }
            catch (Exception ex)
            {
                lock (AppSettings.SaveLock)
                    s.TweakBackup.Remove("oled.screenoff");
                return "Não foi possível salvar a cópia antes da alteração: " + ex.Message;
            }
        }

        uint targetSeconds = (uint)(Math.Clamp(minutes, 0, 600) * 60);
        if (!store.WriteScreenOffSeconds(scheme, targetSeconds))
            return "O Windows recusou o novo tempo de desligamento da tela.";
        return "";
    }

    public static void RestoreOled(AppSettings s) => _ = RestoreOledConfirmed(s);

    internal static IReadOnlyList<string> RestoreOledConfirmed(AppSettings s) =>
        RestoreOledCore(s, RealOledPowerStore.Instance);

    internal static IReadOnlyList<string> RestoreOledCore(AppSettings s, IOledPowerStore store, Action? save = null)
    {
        var failed = new List<string>();
        bool changed = false;
        if (s.Read(x => x.TweakBackup.GetValueOrDefault("oled.autohide")) is string a)
        {
            bool target = a == "1";
            store.WriteTaskbarAutoHide(target);
            if (store.ReadTaskbarAutoHide() == target)
            {
                lock (AppSettings.SaveLock)
                    s.TweakBackup.Remove("oled.autohide");
                changed = true;
            }
            else
                failed.Add("Ocultar barra de tarefas (OLED)");
        }
        if (s.Read(x => x.TweakBackup.GetValueOrDefault("oled.screenoff")) is string m)
        {
            if (TryParseV2ScreenOff(m, out string schemeGuid, out uint expectedSeconds))
            {
                bool wrote = store.WriteScreenOffSeconds(schemeGuid, expectedSeconds);
                int? reread = store.ReadScreenOffSeconds(schemeGuid);
                if (wrote && reread is int actual && actual >= 0 && (uint)actual == expectedSeconds)
                {
                    lock (AppSettings.SaveLock)
                        s.TweakBackup.Remove("oled.screenoff");
                    changed = true;
                }
                else
                    failed.Add("Desligamento da tela (OLED)");
            }
            else if (int.TryParse(m, out int min) && min >= 0)
            {
                Infrastructure.AppLog.Info("oled", $"Restaurando registro legado de oled.screenoff ({min} min): precisão limitada em minutos e sem GUID do plano original.");
                string? activeRaw = store.ActiveScheme();
                if (!Guid.TryParse(activeRaw, out var activeGuid))
                {
                    failed.Add("Desligamento da tela (OLED) (registro legado com precisão limitada; plano ativo indisponível)");
                }
                else
                {
                    string active = activeGuid.ToString("D");
                    int clamped = Math.Clamp(min, 0, 600);
                    uint targetSeconds = (uint)(clamped * 60);
                    bool wrote = store.WriteScreenOffSeconds(active, targetSeconds);
                    int? reread = store.ReadScreenOffSeconds(active);
                    if (wrote && reread is int actual && actual >= 0 && (uint)actual == targetSeconds)
                    {
                        lock (AppSettings.SaveLock)
                            s.TweakBackup.Remove("oled.screenoff");
                        changed = true;
                    }
                    else
                        failed.Add("Desligamento da tela (OLED) (registro legado com precisão limitada)");
                }
            }
            else
                failed.Add("Desligamento da tela (OLED): cópia inválida");
        }
        foreach (var unknown in s.Read(x => x.TweakBackup.Keys.Where(k => k.StartsWith("oled.", StringComparison.Ordinal) && k is not ("oled.autohide" or "oled.screenoff")).ToList()))
            failed.Add($"Sem restaurador disponível para: {unknown}");
        if (changed) (save ?? s.Save)();
        return failed;
    }

    /// <summary>Windows 11 24H2 Automatic Color Management (ACM): lê/define via DisplayConfig (ou indica se indisponível).</summary>
    public static bool IsAutoColorManagementSupported => Environment.OSVersion.Version.Build >= 26100;

    public static bool SetAutoColorManagement(bool on)
    {
        if (!IsAutoColorManagementSupported) return false;
        int changed = 0;
        if (PInvoke.GetDisplayConfigBufferSizes(QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, out uint np, out uint nm) != WIN32_ERROR.ERROR_SUCCESS || np == 0) return false;
        var paths = new byte[np * PathSize];
        var modes = new byte[nm * ModeSize];
        fixed (byte* pPaths = paths, pModes = modes)
        {
            if (PInvoke.QueryDisplayConfig(QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS, &np, (DISPLAYCONFIG_PATH_INFO*)pPaths, &nm, (DISPLAYCONFIG_MODE_INFO*)pModes, null) != WIN32_ERROR.ERROR_SUCCESS)
                return false;
        }
        for (int i = 0; i < np; i++)
        {
            int o = i * PathSize + 20;
            uint low = BitConverter.ToUInt32(paths, o);
            int high = BitConverter.ToInt32(paths, o + 4);
            uint id = BitConverter.ToUInt32(paths, o + 8);
            var set = new byte[24];
            // DISPLAYCONFIG_DEVICE_INFO_SET_SDR_WHITE_LEVEL / ACM reserved packet (tipo 13 = SET_RESERVED1 / ACM toggle no WDDM 3.2)
            Header(set, 13, 24, low, high, id);
            BitConverter.GetBytes(on ? 1u : 0u).CopyTo(set, 20);
            fixed (byte* pSet = set)
                if (PInvoke.DisplayConfigSetDeviceInfo((DISPLAYCONFIG_DEVICE_INFO_HEADER*)pSet) == 0) changed++;
        }
        return changed > 0;
    }

    // APPBARDATA tem empacotamento diferente entre x86 e x64 (PInvoke005 em AnyCPU): SHAppBarMessage segue declarada à mão.
    [DllImport("shell32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
}
