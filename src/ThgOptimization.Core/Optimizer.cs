using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ThgOptimization;

/// <summary>Programa (agrupado pelo nome do executável) que pode ser fechado para liberar recursos.</summary>
public sealed class BackgroundApp : INotifyPropertyChanged
{
    public string ProcessName { get; init; } = "";
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public long MemoryBytes { get; init; }
    public int Count { get; init; }
    public bool HasWindow { get; init; }
    public bool Suggested { get; init; }
    public string MemoryText => $"{MemoryBytes / 1048576.0:N0} MB";

    private bool _selected;
    public bool Selected
    {
        get => _selected;
        set { _selected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record CleanupResult(long FreedBytes, bool StandbyPurged, string? StandbyError);
public sealed record CloseResult(List<string> Closed, List<string> NotClosed);

/// <summary>Limpeza de memória e fechamento de programas em segundo plano.</summary>
public static class Optimizer
{
    /// <summary>Processos que nunca aparecem na lista (sistema, segurança, drivers, o próprio app).</summary>
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost",
        "dwm", "explorer", "fontdrvhost", "sihost", "ctfmon", "taskhostw", "RuntimeBroker", "StartMenuExperienceHost",
        "ShellExperienceHost", "SearchHost", "SearchIndexer", "TextInputHost", "SecurityHealthService", "SecurityHealthSystray",
        "MsMpEng", "NisSrv", "SgrmBroker", "audiodg", "conhost", "dllhost", "spoolsv", "WmiPrvSE", "LockApp", "ApplicationFrameHost",
        "SystemSettings", "smartscreen", "MemCompression", "Secure System", "WUDFHost", "dasHost", "nvcontainer", "NVDisplay.Container",
        "atiesrxx", "atieclxx", "amdfendrsr", "RadeonSoftware", "igfxEM", "PawnIO", "tHgOptimization", "cmd", "powershell", "WindowsTerminal",
        "OpenConsole", "devenv", "Code", "dotnet",
    };

    /// <summary>Processos de segundo plano seguros de fechar durante o jogo (pré-marcados).</summary>
    private static readonly Dictionary<string, string> SuggestedApps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["OneDrive"] = "Sincronização do OneDrive (pode usar disco e rede)",
        ["ms-teams"] = "Microsoft Teams",
        ["Teams"] = "Microsoft Teams (clássico)",
        ["Skype"] = "Skype",
        ["PhoneExperienceHost"] = "Vincular ao Celular",
        ["YourPhone"] = "Vincular ao Celular",
        ["Widgets"] = "Widgets do Windows",
        ["WidgetService"] = "Serviço de Widgets",
        ["AdobeARM"] = "Atualizador da Adobe",
        ["CCXProcess"] = "Adobe Creative Cloud",
        ["Creative Cloud"] = "Adobe Creative Cloud",
        ["AdobeIPCBroker"] = "Adobe (comunicação em segundo plano)",
        ["GoogleDriveFS"] = "Google Drive",
        ["Dropbox"] = "Dropbox",
        ["Cortana"] = "Cortana",
        ["OfficeClickToRun"] = "Atualizador do Office",
    };

    public static List<BackgroundApp> ListApps()
    {
        int session;
        using (var me = Process.GetCurrentProcess()) session = me.SessionId;
        var groups = new Dictionary<string, List<Process>>(StringComparer.OrdinalIgnoreCase);
        // Cada Process segura um handle do processo: todos são liberados no fim (antes ficavam para o coletor de lixo).
        var all = Process.GetProcesses();
        try
        {
            return Group(all, session, groups);
        }
        finally
        {
            foreach (var p in all) p.Dispose();
        }
    }

    private static List<BackgroundApp> Group(Process[] all, int session, Dictionary<string, List<Process>> groups)
    {
        foreach (var p in all)
        {
            try
            {
                if (p.SessionId != session || Protected.Contains(p.ProcessName) || Core.Software.ProcessPolicyDb.IsNeverKill(p.ProcessName)) continue;
                if (!groups.TryGetValue(p.ProcessName, out var list)) groups[p.ProcessName] = list = new List<Process>();
                list.Add(p);
            }
            catch (Exception swallowed) { Infrastructure.AppLog.Debug("optimizer", swallowed); }
        }

        var result = new List<BackgroundApp>();
        foreach (var (name, procs) in groups)
        {
            bool hasWindow = procs.Any(p => SafeWindow(p) != IntPtr.Zero);
            bool suggested = SuggestedApps.ContainsKey(name);
            if (!hasWindow && !suggested) continue; // processos auxiliares sem janela ficam de fora

            string title = name, detail;
            try
            {
                string? exePath = Infrastructure.ProcessUtil.ImagePath(procs[0]);
                if (!string.IsNullOrEmpty(exePath))
                {
                    var fvi = FileVersionInfo.GetVersionInfo(exePath);
                    if (!string.IsNullOrEmpty(fvi.FileDescription)) title = fvi.FileDescription;
                }
            }
            catch (Exception swallowed) { Infrastructure.AppLog.Debug("optimizer", swallowed); }
            detail = suggested ? SuggestedApps[name] : hasWindow ? "Programa aberto" : "";
            if (procs.Count > 1) detail += $" · {procs.Count} processos";
            long mem = procs.Sum(p => { try { return p.WorkingSet64; } catch { return 0L; } });

            result.Add(new BackgroundApp
            {
                ProcessName = name, Title = title, Detail = detail, MemoryBytes = mem, Count = procs.Count,
                HasWindow = hasWindow, Suggested = suggested, Selected = suggested
            });
        }
        return result.OrderByDescending(a => a.Suggested).ThenByDescending(a => a.MemoryBytes).ToList();
    }

    private static IntPtr SafeWindow(Process p) { try { return p.MainWindowHandle; } catch { return IntPtr.Zero; } }

    /// <summary>
    /// Fecha os programas: com janela → pede para fechar (como clicar no X), sem forçar, para não perder nada
    /// não salvo; sem janela (segundo plano) → encerra.
    /// </summary>
    public static CloseResult CloseApps(IEnumerable<BackgroundApp> apps)
    {
        int session;
        using (var me = Process.GetCurrentProcess()) session = me.SessionId;
        var list = apps.ToList();
        var closed = new List<string>(list.Count);
        var notClosed = new List<string>();
        foreach (var app in list)
        {
            var procs = Process.GetProcessesByName(app.ProcessName);
            foreach (var p in procs)
            using (p)
            {
                try
                {
                    if (p.SessionId != session) continue;
                    if (SafeWindow(p) != IntPtr.Zero) p.CloseMainWindow();
                    else if (app.Suggested) p.Kill();
                }
                catch (Exception swallowed) { Infrastructure.AppLog.Debug("optimizer", swallowed); }
            }
        }
        // Dá até 4 s no total para todos fecharem em paralelo, em vez de 4 s em série por app.
        var pending = new List<BackgroundApp>(list);
        var sw = Stopwatch.StartNew();
        while (pending.Count > 0 && sw.Elapsed.TotalSeconds < 4)
        {
            pending.RemoveAll(a => !Infrastructure.ProcessUtil.IsRunning(a.ProcessName));
            if (pending.Count > 0) Thread.Sleep(200);
        }
        foreach (var app in list)
        {
            if (!Infrastructure.ProcessUtil.IsRunning(app.ProcessName)) closed.Add(app.Title);
            else notClosed.Add(app.Title);
        }
        return new CloseResult(closed, notClosed);
    }

    /// <summary>
    /// Esvazia a lista de espera (standby) da RAM, como o ISLC. Ela é cache que o Windows libera sozinho quando precisa; esvaziá-la
    /// antes de jogar ajuda quando a RAM está quase cheia e o jogo engasga ao carregar áreas novas. A memória dos programas abertos
    /// não é tocada: mandá-la para o disco faria cada um deles voltar a buscá-la com page faults, no meio do jogo.
    /// </summary>
    public static CleanupResult CleanMemory()
    {
        var beforeLists = MemoryLists();
        long beforeAvail = AvailableBytes();
        bool purged = Infrastructure.NativePerfApi.PurgeStandbyList(flushModified: false, out string? error);

        Thread.Sleep(300);
        long freed = MeasureFreedBytes(beforeLists, beforeAvail);
        return new CleanupResult(freed, purged, error);
    }

    private static long MeasureFreedBytes((long Free, long Standby)? beforeLists, long beforeAvail)
    {
        if (beforeLists is { } b && MemoryLists() is { } a)
            return Math.Max(0, Math.Max(a.Free - b.Free, b.Standby - a.Standby));
        return Math.Max(0, AvailableBytes() - beforeAvail);
    }

    public static (long Total, long Available) MemoryStatus()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref m) ? ((long)m.ullTotalPhys, (long)m.ullAvailPhys) : (0, 0);
    }

    /// <summary>Memória comprometida sobre o limite de commit (RAM + arquivo de paginação), em %. Null se o Windows não informar.</summary>
    public static double? CommitPercent()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m) || m.ullTotalPageFile == 0) return null;
        return 100.0 * (m.ullTotalPageFile - m.ullAvailPageFile) / m.ullTotalPageFile;
    }

    private static long AvailableBytes() => MemoryStatus().Available;

    /// <summary>Só esvazia a memória em espera (standby), sem mexer na memória dos programas. É o que o ISLC faz durante o jogo.</summary>
    public static bool PurgeStandby() => Infrastructure.NativePerfApi.PurgeStandbyList();

    /// <summary>Ação rápida: grava as páginas modificadas no disco e esvazia a memória em espera (Standby + Modified).</summary>
    public static (bool Ok, long FreedBytes, string? Error) PurgeMemoryLists()
    {
        var beforeLists = MemoryLists();
        long beforeAvail = AvailableBytes();
        bool ok = Infrastructure.NativePerfApi.PurgeStandbyList(flushModified: true, out string? error);
        Thread.Sleep(300);
        return (ok, MeasureFreedBytes(beforeLists, beforeAvail), error);
    }

    /// <summary>Memória livre de verdade e memória em espera (cache), em bytes. null se o Windows não informar.</summary>
    public static unsafe (long Free, long Standby)? MemoryLists()
    {
        Infrastructure.NativePerfApi.EnsurePrivilege("SeProfileSingleProcessPrivilege");
        long* buf = stackalloc long[22]; // SYSTEM_MEMORY_LIST_INFORMATION: 5 contadores + 8 standby por prioridade + 8 + 1
        int status = NtQuerySystemInformation(80, buf, 22 * sizeof(long), out _);
        if (status != 0) return null;
        long page = Environment.SystemPageSize;
        long free = (buf[0] + buf[1]) * page; // páginas zeradas + livres
        long standbyPages = 0;
        for (int i = 5; i < 13; i++) standbyPages += buf[i];
        return (free, standbyPages * page);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("ntdll.dll")] private static extern unsafe int NtQuerySystemInformation(int infoClass, long* info, int length, out int returned);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
}
