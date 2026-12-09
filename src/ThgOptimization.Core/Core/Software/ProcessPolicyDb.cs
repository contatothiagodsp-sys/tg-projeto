using System.Collections.Frozen;

namespace ThgOptimization.Core.Software;

/// <summary>
/// Banco unificado de políticas de processos (Single Source of Truth para AntiCheat, NeverKill, NeverSuspend e NeverEcoQoS).
/// Garante que Discord, Spotify, OBS, Voicemeeter e daemons de RGB/Fans (L-Connect, SignalRGB, OpenRGB, iCUE) nunca sejam
/// congelados ou colocados em EcoQoS, e protege jogos/clientes sob anti-cheats modernos (Vanguard, EAC, BattlEye, FACEIT,
/// EA Javelin, GameGuard, ACE, Ricochet).
/// </summary>
public static class ProcessPolicyDb
{
    public static readonly FrozenSet<string> AntiCheatProcesses = new[]
    {
        // Riot Vanguard
        "vgc", "vgtray", "vgm", "VALORANT", "VALORANT-Win64-Shipping",
        // Easy Anti-Cheat & EOS
        "EasyAntiCheat", "EasyAntiCheat_EOS", "EasyAntiCheat_Setup",
        // BattlEye
        "BEService", "BEDaisy", "BEClient_x64",
        // FACEIT Anti-Cheat
        "FACEIT", "faceitservice", "faceitclient",
        // EA Javelin (ex-EA AntiCheat)
        "EAAntiCheat.GameService", "EAAntiCheat.GameServiceLauncher",
        // Ricochet
        "atvi-randgrid_sr",
        // nProtect GameGuard
        "GameMon", "GameMon64", "npggNT64",
        // Anti-Cheat Expert (ACE)
        "SGuard64", "SGuardSvc64", "ACE-Tray",
        // HoYoverse
        "HoYoKProtect",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static readonly FrozenSet<string> AntiCheatGameExes = new[]
    {
        "VALORANT-Win64-Shipping.exe",
        "FortniteClient-Win64-Shipping.exe",
        "r5apex.exe",
        "r5apex_dx12.exe",
        "cod.exe",
        "RainbowSix.exe",
        "RainbowSix_Vulkan.exe",
        "TslGame.exe",
        "Discovery.exe",
        "FC26.exe",
        "FC25.exe",
        "FC24.exe",
        "bf2042.exe",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static readonly FrozenSet<string> SystemCriticalNeverKill = new[]
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost",
        "dwm", "explorer", "fontdrvhost", "sihost", "ctfmon", "taskhostw", "RuntimeBroker", "StartMenuExperienceHost",
        "ShellExperienceHost", "SearchHost", "SearchIndexer", "TextInputHost", "SecurityHealthService", "SecurityHealthSystray",
        "MsMpEng", "NisSrv", "SgrmBroker", "audiodg", "conhost", "dllhost", "spoolsv", "WmiPrvSE", "LockApp", "ApplicationFrameHost",
        "SystemSettings", "smartscreen", "MemCompression", "Secure System", "WUDFHost", "dasHost",
        "nvcontainer", "NVDisplay.Container", "atiesrxx", "atieclxx", "amdfendrsr", "RadeonSoftware", "igfxEM",
        "PawnIO", "tHgOptimization", "ThgAgent", "cmd", "powershell", "WindowsTerminal", "OpenConsole", "devenv", "Code", "dotnet",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Suítes RGB/Fans/Áudio/Comunicação/Captura que nunca devem ser suspensas (NtSuspendProcess).</summary>
    public static readonly FrozenSet<string> ProtectedDaemons = new[]
    {
        // RGB & Fans & HID
        "L-Connect 3", "LConnect3", "LConnectService", "SignalRgb", "SignalRgbLauncher", "OpenRGB",
        "iCUE", "Corsair.Service", "CorsairDeviceControlService",
        "Razer Synapse", "Razer Synapse 3", "Razer Central",
        "lghub", "lghub_agent", "SteelSeriesGG", "SteelSeriesSonar",
        "FanControl", "GHelper", "LenovoLegionToolkit", "NZXT CAM",
        // Comunicação, Áudio & Captura
        "Discord", "DiscordPTB", "DiscordCanary", "Spotify", "voicemeeter", "voicemeeterpro", "voicemeeter8", "WaveLink",
        "obs64", "obs32", "obs", "obs-ffmpeg-mux", "Streamlabs OBS", "XSplit.Core", "NVIDIA Share",
        // Launchers & Overlays seguros
        "steam", "steamwebhelper", "EpicGamesLauncher", "RiotClientServices",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Processos elegíveis para EcoQoS (apenas navegadores, webhelpers pesados e indexadores — sem Discord/Spotify/daemons).</summary>
    public static readonly FrozenSet<string> EcoQosTargets = new[]
    {
        "chrome", "msedge", "msedgewebview2", "firefox", "opera", "opera_gx", "brave", "vivaldi",
        "EpicGamesLauncher", "EpicWebHelper", "Battle.net", "EADesktop", "EABackgroundService",
        "upc", "UbisoftConnect", "GalaxyClient", "GalaxyClient Helper", "SearchIndexer", "OneDrive",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Processos de segundo plano isolados para E-cores/últimos threads (sem Spotify/OBS/daemons críticos).</summary>
    public static readonly FrozenSet<string> BackgroundCoreTargets = new[]
    {
        "chrome", "msedge", "msedgewebview2", "firefox", "opera", "opera_gx", "brave",
        "steamwebhelper", "EpicGamesLauncher", "EpicWebHelper",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static string Bare(string processName)
    {
        string n = processName.Trim();
        return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
    }

    public static bool IsAntiCheat(string processName) => AntiCheatProcesses.Contains(Bare(processName));

    public static bool IsNeverKill(string processName)
    {
        string bare = Bare(processName);
        return SystemCriticalNeverKill.Contains(bare)
               || AntiCheatProcesses.Contains(bare)
               || ProtectedDaemons.Contains(bare)
               || SoftwareKnowledgeDb.IsNeverKill(bare);
    }

    public static bool IsNeverSuspend(string processName)
    {
        string bare = Bare(processName);
        return SystemCriticalNeverKill.Contains(bare)
               || AntiCheatProcesses.Contains(bare)
               || ProtectedDaemons.Contains(bare)
               || SoftwareKnowledgeDb.IsNeverSuspend(bare);
    }

    public static bool IsNeverEcoQos(string processName)
    {
        string bare = Bare(processName);
        return SystemCriticalNeverKill.Contains(bare)
               || AntiCheatProcesses.Contains(bare)
               || ProtectedDaemons.Contains(bare)
               || SoftwareKnowledgeDb.IsNeverOpenHandle(bare)
               || SoftwareKnowledgeDb.IsNeverKill(bare);
    }

    public static bool IsAntiCheatGame(string exeName, string? gameDir = null, IEnumerable<string>? runningProcessNames = null)
    {
        string bare = Bare(exeName);
        if (AntiCheatProcesses.Contains(bare) || AntiCheatGameExes.Contains(bare + ".exe"))
            return true;

        // CS2 só exige postura restritiva anti-cheat quando o FACEIT AC (ou ESEA/Akros) está ativo.
        if (bare.Equals("cs2", StringComparison.OrdinalIgnoreCase))
        {
            var running = runningProcessNames ?? Infrastructure.ProcessUtil.Snapshot().Select(p => p.Name);
            if (running.Any(p => Bare(p) is "FACEIT" or "faceitservice" or "faceitclient"))
                return true;
        }

        if (!string.IsNullOrEmpty(gameDir))
        {
            try
            {
                if (System.IO.Directory.Exists(System.IO.Path.Combine(gameDir, "EasyAntiCheat"))
                    || System.IO.Directory.Exists(System.IO.Path.Combine(gameDir, "BattlEye"))
                    || System.IO.Directory.Exists(System.IO.Path.Combine(gameDir, "GameGuard"))
                    || System.IO.Directory.Exists(System.IO.Path.Combine(gameDir, "AntiCheatExpert")))
                    return true;
            }
            catch (Exception ex) { Infrastructure.AppLog.Debug("policy", ex); }
        }
        return false;
    }
}
