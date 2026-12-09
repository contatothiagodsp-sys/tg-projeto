namespace ThgOptimization.Core.Software;

public enum SoftwareCategory
{
    GpuSuite,
    OverlayOc,
    CaptureStream,
    AntiCheat,
    RgbOemSuite,
    Antivirus,
    AudioSuite,
    NetworkBloat,
    Launcher,
}

[Flags]
public enum SoftwareFlags
{
    None             = 0,
    NeverOpenHandle  = 1 << 0, // Vanguard-safe / drivers / anti-cheats
    NeverKill        = 1 << 1, // Protegido no Optimizer e ProBalance
    NeverSuspend     = 1 << 2, // Protegido no ProcessPause
    HasOverlay       = 1 << 3, // Injeta hook DX/Vulkan (conflito de empilhamento)
    CapturesVideo    = 1 << 4, // Usa NVENC/VCN + reserva VRAM
    ControlsFans     = 1 << 5, // Conflito com tHg Fans / Super I/O
    ControlsRgb      = 1 << 6, // Conflito com tHg RGB / SMBus
    ControlsGpuOc    = 1 << 7, // Conflito com tHg OC / perfis GPU
    AccessesSuperIo  = 1 << 8, // Contenção de barramento de sensores
    KnownWinRing0    = 1 << 9, // Origem provável de driver WinRing0 inseguro
    HighVramImpact   = 1 << 10,// Consome VRAM em segundo plano (HW accel)
    KnownGameStutter = 1 << 11,// Ex.: Nahimic, Overwolf, cFosSpeed, Razer Cortex
}

public sealed record SoftwareSignature(
    string Id,
    string DisplayName,
    SoftwareCategory Category,
    SoftwareFlags Flags,
    string[] ProcessNames,
    string[] InstallNameMatches,
    string? Guidance = null);

/// <summary>
/// Base unificada de conhecimento de softwares de PC gamer (drivers GPU, overlays, capturadores, anti-cheats,
/// suítes RGB/OEM, áudio, rede e antivírus). Single source of truth para proteções e detecção de conflitos.
/// </summary>
public static class SoftwareKnowledgeDb
{
    public static readonly SoftwareSignature[] Signatures =
    {
        // ---- Anti-Cheats (Vanguard-safe / nunca abrir handle) ----
        new("ac.vanguard", "Riot Vanguard", SoftwareCategory.AntiCheat,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "vgc", "vgtray", "vgm" }, new[] { "Riot Vanguard" }),
        new("ac.eac", "Easy Anti-Cheat", SoftwareCategory.AntiCheat,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "EasyAntiCheat", "EasyAntiCheat_EOS", "EasyAntiCheat_Setup" }, new[] { "Easy Anti-Cheat" }),
        new("ac.battleye", "BattlEye", SoftwareCategory.AntiCheat,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "BEService", "BEDaisy" }, new[] { "BattlEye" }),
        new("ac.faceit", "FACEIT Anti-Cheat", SoftwareCategory.AntiCheat,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "FACEIT", "faceitservice" }, new[] { "FACEIT Anti-Cheat" }),
        new("ac.javelin", "EA Javelin AntiCheat", SoftwareCategory.AntiCheat,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "EAAntiCheat.GameService", "EAAntiCheat.GameServiceLauncher" }, new[] { "EA AntiCheat" }),
        new("ac.ricochet", "Call of Duty Ricochet", SoftwareCategory.AntiCheat,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "atvi-randgrid_sr" }, Array.Empty<string>()),
        new("ac.hoyok", "HoYoverse Anti-Cheat", SoftwareCategory.AntiCheat,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "HoYoKProtect" }, Array.Empty<string>()),
        new("ac.ace", "Anti-Cheat Expert (ACE)", SoftwareCategory.AntiCheat,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "SGuard64", "SGuardSvc64", "ACE-Tray" }, Array.Empty<string>()),
        new("ac.gameguard", "nProtect GameGuard", SoftwareCategory.AntiCheat,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "GameMon", "GameMon64", "npggNT64" }, Array.Empty<string>()),

        // ---- Drivers & Suítes GPU ----
        new("drv.nvidia", "Driver NVIDIA (Contêiner base)", SoftwareCategory.GpuSuite,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "nvcontainer", "NVDisplay.Container" }, Array.Empty<string>()),
        new("gpu.nvapp", "NVIDIA App / Overlay", SoftwareCategory.GpuSuite,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.HasOverlay | SoftwareFlags.CapturesVideo,
            new[] { "NVIDIA Overlay", "NVIDIA Share" }, new[] { "NVIDIA App", "NVIDIA GeForce Experience" },
            "Se você usa o overlay do tHg e não grava replay instantâneo, desligue o NVIDIA Overlay no NVIDIA App para poupar VRAM e evitar empilhamento."),
        new("drv.amd", "Driver AMD (Serviços base)", SoftwareCategory.GpuSuite,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "atiesrxx", "atieclxx", "amdfendrsr" }, Array.Empty<string>()),
        new("gpu.adrenalin", "AMD Software: Adrenalin", SoftwareCategory.GpuSuite,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.HasOverlay | SoftwareFlags.CapturesVideo | SoftwareFlags.ControlsGpuOc,
            new[] { "RadeonSoftware", "AMDRSServ" }, new[] { "AMD Software" },
            "Evite aplicar ajustes de clock/energia no Adrenalin e no tHg OC ao mesmo tempo."),
        new("drv.intel", "Driver Intel (Gerenciador base)", SoftwareCategory.GpuSuite,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "igfxEM" }, Array.Empty<string>()),
        new("gpu.intel", "Intel Graphics Software", SoftwareCategory.GpuSuite,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.HasOverlay | SoftwareFlags.ControlsGpuOc,
            new[] { "IntelGraphicsSoftware", "ArcControl" }, new[] { "Intel Graphics Software", "Intel Arc Control" }),
        new("gpu.nvbroadcast", "NVIDIA Broadcast", SoftwareCategory.CaptureStream,
            SoftwareFlags.NeverKill | SoftwareFlags.HighVramImpact,
            new[] { "NVIDIA Broadcast", "NVIDIA Broadcast UI" }, new[] { "NVIDIA Broadcast" },
            "NVIDIA Broadcast reserva ~500–900 MB de VRAM e Tensor cores para filtros de áudio/câmera."),

        // ---- Overlays, OC & Sensores ----
        new("ov.afterburner", "MSI Afterburner", SoftwareCategory.OverlayOc,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.ControlsFans | SoftwareFlags.ControlsGpuOc | SoftwareFlags.AccessesSuperIo,
            new[] { "MSIAfterburner" }, new[] { "MSI Afterburner" },
            "MSI Afterburner controla fans e clocks da GPU: não controle os mesmos canais pelo tHg simultaneamente."),
        new("ov.rtss", "RivaTuner Statistics Server (RTSS)", SoftwareCategory.OverlayOc,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.HasOverlay,
            new[] { "RTSS", "RTSSHooksLoader64", "EncoderServer64" }, new[] { "RivaTuner Statistics Server" }),
        new("ov.fancontrol", "FanControl", SoftwareCategory.OverlayOc,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.ControlsFans | SoftwareFlags.AccessesSuperIo,
            new[] { "FanControl" }, new[] { "FanControl" },
            "FanControl e tHg Fans acessam o mesmo chip Super I/O da placa-mãe: mantenha apenas um controlando as ventoinhas."),
        new("ov.hwinfo", "HWiNFO", SoftwareCategory.OverlayOc,
            SoftwareFlags.NeverKill | SoftwareFlags.AccessesSuperIo,
            new[] { "HWiNFO64", "HWiNFO32" }, new[] { "HWiNFO" }),
        new("ov.overwolf", "Overwolf", SoftwareCategory.OverlayOc,
            SoftwareFlags.HasOverlay | SoftwareFlags.KnownGameStutter,
            new[] { "Overwolf", "OverwolfBrowser", "OverwolfHelper" }, new[] { "Overwolf" },
            "O Overwolf injeta overlay Web/Chromium nos jogos e costuma reduzir o 1% low em PCs com 8 GB de VRAM ou 16 GB de RAM."),
        new("ov.lossless", "Lossless Scaling", SoftwareCategory.OverlayOc,
            SoftwareFlags.NeverKill | SoftwareFlags.HasOverlay,
            new[] { "LosslessScaling" }, new[] { "Lossless Scaling" }),
        new("ov.specialk", "Special K", SoftwareCategory.OverlayOc,
            SoftwareFlags.NeverKill | SoftwareFlags.HasOverlay,
            new[] { "SKIF", "SKIFsvc64" }, new[] { "Special K" }),
        new("ov.capframex", "CapFrameX", SoftwareCategory.OverlayOc,
            SoftwareFlags.NeverKill | SoftwareFlags.HasOverlay,
            new[] { "CapFrameX" }, new[] { "CapFrameX" }),
        new("ov.gpuz", "GPU-Z", SoftwareCategory.OverlayOc,
            SoftwareFlags.NeverKill | SoftwareFlags.AccessesSuperIo,
            new[] { "GPU-Z" }, new[] { "GPU-Z" }),
        new("ov.hwmonitor", "CPUID HWMonitor / AIDA64", SoftwareCategory.OverlayOc,
            SoftwareFlags.NeverKill | SoftwareFlags.AccessesSuperIo | SoftwareFlags.KnownWinRing0,
            new[] { "HWMonitor", "aida64" }, new[] { "CPUID HWMonitor", "AIDA64" }),
        new("ov.processlasso", "Process Lasso", SoftwareCategory.OverlayOc,
            SoftwareFlags.NeverKill | SoftwareFlags.KnownGameStutter,
            new[] { "ProcessLasso", "ProcessGovernor" }, new[] { "Process Lasso" },
            "Process Lasso e o ProBalance do Modo Jogo ajustam afinidade/prioridade: evite deixar ambos atuando no mesmo jogo."),
        new("ov.xboxbar", "Xbox Game Bar", SoftwareCategory.OverlayOc,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.HasOverlay | SoftwareFlags.CapturesVideo,
            new[] { "GameBar", "GameBarFTServer" }, new[] { "Xbox Game Bar" }),

        // ---- Captura, Stream & Voz ----
        new("cap.obs", "OBS Studio", SoftwareCategory.CaptureStream,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.CapturesVideo,
            new[] { "obs64", "obs32", "obs", "obs-ffmpeg-mux" }, new[] { "OBS Studio" }),
        new("cap.streamlabs", "Streamlabs / XSplit", SoftwareCategory.CaptureStream,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.CapturesVideo,
            new[] { "Streamlabs OBS", "XSplit.Core" }, new[] { "Streamlabs", "XSplit" }),
        new("cap.discord", "Discord", SoftwareCategory.CaptureStream,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.HasOverlay | SoftwareFlags.HighVramImpact,
            new[] { "Discord", "DiscordPTB", "DiscordCanary" }, new[] { "Discord" },
            "Em placas com 8 GB de VRAM ou menos, desligar o Overlay do jogo e a Aceleração de Hardware nas configurações do Discord libera 300–600 MB de VRAM."),
        new("cap.medal", "Medal.tv", SoftwareCategory.CaptureStream,
            SoftwareFlags.HasOverlay | SoftwareFlags.CapturesVideo | SoftwareFlags.HighVramImpact,
            new[] { "Medal", "MedalEncoder" }, new[] { "Medal" },
            "Medal mantém gravação contínua em segundo plano usando encoder e VRAM."),
        new("cap.steelseries", "SteelSeries GG / Moments", SoftwareCategory.CaptureStream,
            SoftwareFlags.HasOverlay | SoftwareFlags.CapturesVideo,
            new[] { "SteelSeriesGG", "SteelSeriesMoments", "SteelSeriesSonar" }, new[] { "SteelSeries GG" }),
        new("cap.wavelink", "Elgato Wave Link", SoftwareCategory.CaptureStream,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "WaveLink" }, new[] { "Elgato Wave Link" }),
        new("app.wallpaper", "Wallpaper Engine", SoftwareCategory.CaptureStream,
            SoftwareFlags.HighVramImpact,
            new[] { "wallpaper32", "wallpaper64" }, new[] { "Wallpaper Engine" },
            "Configure o Wallpaper Engine para pausar em segundo plano / tela cheia para não consumir GPU e VRAM durante os jogos."),

        // ---- Suítes RGB / OEM / Bloatware ----
        new("rgb.armoury", "ASUS Armoury Crate / Aura", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.ControlsRgb | SoftwareFlags.ControlsFans | SoftwareFlags.AccessesSuperIo | SoftwareFlags.KnownGameStutter,
            new[] { "ArmouryCrate", "LightingService", "AuraService", "ArmourySwAgent" }, new[] { "Armoury Crate", "AURA" },
            "Armoury Crate/LightingService compete pelo barramento RGB/Super I/O e frequentemente gera picos de CPU durante jogos."),
        new("rgb.msicenter", "MSI Center / Dragon Center", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.ControlsRgb | SoftwareFlags.ControlsFans | SoftwareFlags.AccessesSuperIo,
            new[] { "MSI.CentralServer", "LEDKeeper2", "Dragon Center" }, new[] { "MSI Center", "Dragon Center" }),
        new("rgb.icue", "Corsair iCUE", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.ControlsRgb | SoftwareFlags.ControlsFans | SoftwareFlags.AccessesSuperIo,
            new[] { "iCUE", "Corsair.Service" }, new[] { "Corsair iCUE" }),
        new("rgb.gcc", "Gigabyte Control Center / RGB Fusion", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.ControlsRgb | SoftwareFlags.ControlsFans,
            new[] { "GigabyteControlCenter", "RGBFusion", "SelLedV2" }, new[] { "GIGABYTE Control Center", "RGB Fusion" }),
        new("rgb.synapse", "Razer Synapse", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.ControlsRgb,
            new[] { "Razer Synapse", "Razer Synapse 3", "Razer Central" }, new[] { "Razer Synapse" }),
        new("rgb.cortex", "Razer Cortex", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.KnownGameStutter,
            new[] { "RazerCortex", "RazerCortexService" }, new[] { "Razer Cortex" },
            "Se o Razer Cortex (Game Booster) estiver rodando junto com o Modo Jogo do tHg, os dois disputam prioridade de processos. Desative o boost de um deles."),
        new("rgb.ghub", "Logitech G HUB", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.ControlsRgb,
            new[] { "lghub", "lghub_agent" }, new[] { "Logitech G HUB" }),
        new("rgb.signal", "SignalRGB / OpenRGB", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.ControlsRgb,
            new[] { "SignalRgb", "SignalRgbLauncher", "OpenRGB" }, new[] { "SignalRGB", "OpenRGB" }),
        new("rgb.lconnect", "Lian Li L-Connect 3", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.ControlsRgb | SoftwareFlags.ControlsFans | SoftwareFlags.AccessesSuperIo,
            new[] { "L-Connect 3", "LConnect3", "LConnectService" }, new[] { "L-Connect 3" },
            "L-Connect 3 controla controladores Lian Li UNI FAN/LCD: evite controlar as mesmas portas pelo tHg ao mesmo tempo."),
        new("rgb.nzxt", "NZXT CAM", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.ControlsRgb | SoftwareFlags.ControlsFans | SoftwareFlags.AccessesSuperIo | SoftwareFlags.HasOverlay,
            new[] { "NZXT CAM" }, new[] { "NZXT CAM" }),
        new("oem.ghelper", "ASUS G-Helper", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.NeverKill | SoftwareFlags.ControlsFans | SoftwareFlags.ControlsRgb,
            new[] { "GHelper" }, new[] { "G-Helper" }),
        new("oem.legion", "Lenovo Legion Toolkit / Vantage", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.NeverKill | SoftwareFlags.ControlsFans | SoftwareFlags.ControlsRgb,
            new[] { "LenovoLegionToolkit", "LenovoVantageService" }, new[] { "Lenovo Legion Toolkit", "Lenovo Vantage" }),
        new("oem.omen", "HP OMEN Gaming Hub", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.ControlsFans | SoftwareFlags.ControlsRgb | SoftwareFlags.HasOverlay,
            new[] { "OmenCommandCenterBackground", "OMENGamingHub" }, new[] { "OMEN Gaming Hub" }),
        new("oem.nitro", "Acer NitroSense / PredatorSense", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.ControlsFans | SoftwareFlags.ControlsRgb,
            new[] { "NitroSense", "PredatorSense" }, new[] { "NitroSense", "PredatorSense" }),
        new("oem.awcc", "Dell Alienware Command Center", SoftwareCategory.RgbOemSuite,
            SoftwareFlags.ControlsFans | SoftwareFlags.ControlsRgb | SoftwareFlags.ControlsGpuOc,
            new[] { "AWCC", "AWCCBackgroundServer" }, new[] { "Alienware Command Center" }),

        // ---- Áudio & Rede OEM ----
        new("aud.voicemeeter", "Voicemeeter", SoftwareCategory.AudioSuite,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "voicemeeter", "voicemeeterpro", "voicemeeter8" }, new[] { "Voicemeeter" }),
        new("aud.nahimic", "Nahimic / Sonic Studio", SoftwareCategory.AudioSuite,
            SoftwareFlags.KnownGameStutter,
            new[] { "NahimicService", "NahimicSvc64", "SS3Svc64" }, new[] { "Nahimic", "Sonic Studio" },
            "Serviços de áudio Nahimic costumam injetar hooks em jogos DX11/DX12 e causar engasgos de áudio/frame pacing."),
        new("net.cfos", "cFosSpeed / Killer Network", SoftwareCategory.NetworkBloat,
            SoftwareFlags.KnownGameStutter,
            new[] { "cfosspeed", "KillerNetworkService" }, new[] { "cFosSpeed", "Killer Performance Suite" },
            "Traffic shapers como cFosSpeed podem adicionar latência de DPC/NDIS em conexões de fibra modernas."),

        // ---- Navegadores / VRAM em repouso ----
        new("app.browsers", "Navegadores (Chrome/Edge/Opera GX)", SoftwareCategory.Launcher,
            SoftwareFlags.HighVramImpact,
            new[] { "chrome", "msedge", "opera", "opera_gx", "vivaldi", "brave", "firefox" }, Array.Empty<string>()),

        // ---- Launchers ----
        new("ln.steam", "Steam", SoftwareCategory.Launcher,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.HasOverlay,
            new[] { "steam", "steamwebhelper" }, new[] { "Steam" }),
        new("ln.epic", "Epic Games Launcher", SoftwareCategory.Launcher,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "EpicGamesLauncher" }, new[] { "Epic Games Launcher" }),
        new("ln.battlenet", "Battle.net", SoftwareCategory.Launcher,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "Battle.net", "Battle.net Agent" }, new[] { "Battle.net" }),
        new("ln.ea", "EA App", SoftwareCategory.Launcher,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.HasOverlay,
            new[] { "EADesktop", "EABackgroundService" }, new[] { "EA app" }),
        new("ln.ubisoft", "Ubisoft Connect", SoftwareCategory.Launcher,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.HasOverlay,
            new[] { "upc", "UbisoftConnect" }, new[] { "Ubisoft Connect" }),
        new("ln.gog", "GOG Galaxy", SoftwareCategory.Launcher,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend | SoftwareFlags.HasOverlay,
            new[] { "GalaxyClient" }, new[] { "GOG GALAXY" }),
        new("ln.riot", "Riot Client", SoftwareCategory.Launcher,
            SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "RiotClientServices", "RiotClientUx", "RiotClientUxRender", "LeagueClientUx", "LeagueClientUxRender" }, new[] { "Riot Client" }),

        // ---- Antivírus ----
        new("av.defender", "Microsoft Defender", SoftwareCategory.Antivirus,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "MsMpEng", "NisSrv", "SecurityHealthService" }, Array.Empty<string>()),
        new("av.kaspersky", "Kaspersky", SoftwareCategory.Antivirus,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "avp", "avpui" }, new[] { "Kaspersky" }),
        new("av.malwarebytes", "Malwarebytes", SoftwareCategory.Antivirus,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "MBAMService", "mbam" }, new[] { "Malwarebytes" }),
        new("av.bitdefender", "Bitdefender", SoftwareCategory.Antivirus,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "bdagent", "vsserv", "bdservicehost" }, new[] { "Bitdefender" }),
        new("av.eset", "ESET", SoftwareCategory.Antivirus,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "egui", "ekrn" }, new[] { "ESET" }),
        new("av.avast", "Avast / AVG", SoftwareCategory.Antivirus,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "AvastSvc", "AvastUI", "AVGSvc", "AVGUI" }, new[] { "Avast", "AVG" }),
        new("av.norton", "Norton", SoftwareCategory.Antivirus,
            SoftwareFlags.NeverOpenHandle | SoftwareFlags.NeverKill | SoftwareFlags.NeverSuspend,
            new[] { "NortonSecurity", "nsWscSvc" }, new[] { "Norton" }),
    };

    private static readonly Dictionary<string, SoftwareSignature> ByProcess = BuildProcessIndex();

    private static Dictionary<string, SoftwareSignature> BuildProcessIndex()
    {
        var map = new Dictionary<string, SoftwareSignature>(StringComparer.OrdinalIgnoreCase);
        foreach (var sig in Signatures)
            foreach (var proc in sig.ProcessNames)
                map.TryAdd(NormalizeProc(proc), sig);
        return map;
    }

    private static string NormalizeProc(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    public static SoftwareSignature? MatchProcess(string processName) =>
        ByProcess.TryGetValue(NormalizeProc(processName), out var sig) ? sig : null;

    public static bool HasFlag(string processName, SoftwareFlags flag) =>
        MatchProcess(processName) is { } s && (s.Flags & flag) != 0;

    public static bool IsNeverOpenHandle(string processName) => HasFlag(processName, SoftwareFlags.NeverOpenHandle);
    public static bool IsNeverKill(string processName) => HasFlag(processName, SoftwareFlags.NeverKill);
    public static bool IsNeverSuspend(string processName) => HasFlag(processName, SoftwareFlags.NeverSuspend);

    public static IReadOnlyList<SoftwareSignature> MatchRunning(IEnumerable<string> runningProcessNames)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<SoftwareSignature>();
        foreach (var proc in runningProcessNames)
        {
            if (MatchProcess(proc) is { } sig && seen.Add(sig.Id))
                list.Add(sig);
        }
        return list;
    }
}
