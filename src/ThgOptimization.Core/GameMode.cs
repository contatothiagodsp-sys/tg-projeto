using System.Collections.Frozen;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.SystemInformation;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.WindowsAndMessaging;

namespace ThgOptimization;

/// <summary>Uma sessão de jogo medida pelo Modo Jogo (para o "antes e depois" do TURBO).</summary>
public sealed record GameSessionRecord(DateTime Start, string Game, double Minutes, double AvgFps, double Low1Fps, bool AfterTurbo,
                                       double Low01Fps = 0, int Stutters = 0, string? Driver = null, string? Os = null)
{
    /// <summary>Nome da sessão para a tela. Game continua só o nome do jogo: é por ele que o "antes e depois" e a medição do timer agrupam.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Title => $"{Game} · {Start:yyyy-MM-dd HH:mm}";
}

/// <summary>
/// Modo Jogo automático (no estilo Process Lasso / Razer Cortex, sem ficar residente no jogo): percebe quando um jogo
/// da biblioteca vai para a tela e, enquanto ele roda, dá prioridade ao processo, limpa a memória em espera, ativa o plano
/// de alto desempenho e, se o usuário quiser, prende o jogo nos núcleos mais rápidos para jogos (CCD com 3D V-Cache
/// nos Ryzen X3D de dois CCDs, núcleos P nos Intel híbridos). Quando o jogo fecha, desfaz tudo e grava FPS médio e 1% low.
/// </summary>
public sealed class GameModeEngine : IDisposable
{
    public event Action<string, string>? Notify;

    private readonly AppSettings _s;
    private readonly DisplayTuner.IDisplayBackend _displayBackend;
    private readonly ForegroundProbe _probe;
    private readonly ShutdownHooks? _shutdownHooks;
    private readonly TimeProvider _time;
    private bool _disposed;
    private bool _sessionActive;
    private List<LibGame> _library = new();
    private HashSet<string> _libraryExes = new(StringComparer.OrdinalIgnoreCase);

    internal enum SessionShutdownReason { GameExited, EngineDisposed, StartupRecovery }

    internal sealed class ForegroundProbe
    {
        public Func<int?> GetForegroundPid { get; init; } = DefaultForegroundPid;
        public Func<int, string?> GetProcessName { get; init; } = Infrastructure.ProcessUtil.NameOf;
        public Func<int, string?> GetImagePath { get; init; } = Infrastructure.ProcessUtil.ImagePath;
        public Action<int, string, string>? OnGameDetected { get; init; }
    }

    internal sealed class ShutdownHooks
    {
        public Action? ReleaseTimer { get; init; }
        public Action? StopWhea { get; init; }
        public Action? RestoreWlan { get; init; }
        public Action? RestoreEpp { get; init; }
        public Func<List<(string Name, int Strikes)>>? ReadBalancerOffenders { get; init; }
        public Action? DisposeNet { get; init; }
        public Action? DisposeIoProbe { get; init; }
        public Action? RestoreClients { get; init; }
        public Func<int>? RestoreBalancer { get; init; }
        public Action? RestoreEco { get; init; }
        public Action? RestoreCores { get; init; }
        public Action? ResetSelfProcess { get; init; }
        public Action? RestoreGame { get; init; }
        public Action? RestoreNotifications { get; init; }
        public Action? ResumePausedProcesses { get; init; }
        public Action? RestartStoppedServices { get; init; }
        public Func<IReadOnlyList<string>>? RestoreDisplayRefresh { get; init; }
        public Action<string>? ActivatePowerScheme { get; init; }
        public Action<string>? SetPowerOverlay { get; init; }
    }

    // volatile: TickCore escreve na tarefa de fundo e a janela lê sem trava (Active, ActiveProfile, ActiveGamePid).
    private volatile Process? _game;
    private volatile int _activePid;
    private string _gameName = "";
    private DateTime _start;
    private long _sessionStartTicks;
    private int _lastNonGamePid;
    private long _lastNonGameAt;
    private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromSeconds(15);
    private readonly Infrastructure.WlanBoost _wlan = new();
    private string? _prevEppScheme;
    private uint? _prevEppAc;
    private System.Diagnostics.Eventing.Reader.EventLogWatcher? _wheaWatcher;
    private readonly object _sessionGate = new();
    // Ficam nas configurações (não só na memória): um crash no meio do jogo não deixa o PC preso no alto desempenho.
    private string? _prevScheme { get => _s.GameModePrevScheme; set { _s.GameModePrevScheme = value; _s.Save(); } }
    private string? _prevOverlay { get => _s.GameModePrevOverlay; set { _s.GameModePrevOverlay = value; _s.Save(); } }
    private readonly Infrastructure.ITimerResolutionLease _timer = new Infrastructure.WindowsTimerResolutionLease();
    private Infrastructure.CpuSetPlan? _plan;
    // Tick roda numa tarefa de fundo (powercfg/sc.exe não travam a janela); Dispose espera o Tick em andamento.
    private readonly object _sync = new();
    private readonly BackgroundBalancer _balancer = new();
    private readonly BackgroundEcoQos _eco = new();
    private readonly BackgroundCores _cores;
    private readonly ClientDemoter _clients;
    private AutoProfile _profile;
    private DateTime _lastPurge;
    private int _purges;
    private double _fpsSum, _lowSum;
    private int _samples;
    // RAM disponível ao longo da sessão, a cada tick: é a única causa de engasgo que os dados daqui conseguem associar. Limite de 3 h.
    private const int MaxMemorySamples = 3600;
    private readonly List<(DateTime At, double AvailablePercent)> _memorySamples = new();

    public string Status { get; private set; } = "Desligado";
    public bool Active => _game != null;
    /// <summary>Perfil automático da sessão em andamento (null = nenhum jogo aberto).</summary>
    public AutoProfile? ActiveProfile => _game != null ? _profile : null;
    /// <summary>PID do jogo da sessão em andamento (null = nenhum jogo aberto). Para o painel: não abre o processo.</summary>
    public int? ActiveGamePid { get { int p = _activePid; return p > 0 ? p : null; } }
    /// <summary>Quando a sessão em andamento começou.</summary>
    public DateTime ActiveSince => _start;
    /// <summary>Nome e chave do perfil do jogo aberto (null = nenhum). Só leem o que Begin já guardou: não abrem o processo do jogo.</summary>
    public string? ActiveGameName => _game != null ? _gameName : null;
    public string? ActiveGameKey => _game != null ? ProfileKey(_gameName) : null;
    public string CpuName { get; set; } = "";

    /// <summary>O que sobrou da última sessão encerrada, para o tHg Intelligence diagnosticar. Null até a primeira sessão terminar.</summary>
    public sealed record EndedSession(string Game, string Key, DateTime Start, Core.Benchmark.SessionTimeline? Timeline,
                                      IReadOnlyList<(string Name, int Strikes)> BackgroundOffenders, string? InstallDir, string? NetTarget);

    private volatile EndedSession? _lastEnded;
    public EndedSession? LastEnded => _lastEnded;

    /// <summary>Sonda de rede da sessão (ver SessionNetProbe). Só existe com a opção ligada e durante o jogo.</summary>
    private Infrastructure.Intelligence.SessionNetProbe? _net;
    /// <summary>Sonda leve de disco e paginação durante a sessão.</summary>
    private Infrastructure.Intelligence.SessionIoProbe? _ioProbe;
    private double? _lastNetLatencyMs;

    public double? LastNetLatencyMs => _lastNetLatencyMs;
    public (double? DiskMbPerSec, double? PageFaultsPerSec) LastIoSample =>
        _ioProbe is { } p ? (p.LastDiskMbPerSec, p.LastPageFaultsPerSec) : (null, null);

    /// <summary>Linha do tempo da sessão em andamento. volatile: Begin e End rodam na tarefa de fundo, e a amostra vem da janela.</summary>
    private volatile Core.Benchmark.SessionRecorder? _session;
    private long _wheaAtStart = -1, _wheaNow;

    /// <summary>
    /// Uma amostra por segundo, chamada pela janela, que é a dona das linhas de sensor. Só com sessão aberta. Erros de hardware:
    /// monitorados por evento (EventLogWatcher) sem varrer o log a cada 5 s. FrameStats vem da sessão ETW (Vanguard-safe).
    /// </summary>
    public void SampleSession(SensorMonitor monitor, FrameMonitor frames)
    {
        if (ActiveGamePid is not int pid) return;
        Core.Benchmark.SessionRecorder? session;
        lock (_sessionGate) session = _session;
        if (session == null) return;
        long whea = Volatile.Read(ref _wheaNow);
        bool newError = whea > _wheaAtStart && _wheaAtStart >= 0;
        _wheaAtStart = whea;
        bool hot = monitor.CpuTemperature >= 95 || monitor.GpuTemperature >= 90; // perto do limite comum de corte; o gráfico diz "temperatura alta", sem afirmar o corte
        double? netMs = null;
        bool? netLost = null;
        if (_net is { } net && net.TryTake(out double? ms, out bool lost))
        {
            netMs = ms;
            netLost = lost;
            if (ms.HasValue) _lastNetLatencyMs = ms;
        }
        var (diskIo, pageFaults) = _ioProbe is { } io ? io.Sample() : (null, null);
        lock (_sessionGate)
        {
            if (_session == session)
                session.Sample(monitor, frames.GetStats(pid), stuttersThisSecond: 0, hot, newError, netMs, netLost, diskIo, pageFaults);
        }
    }

    public GameModeEngine(AppSettings s) : this(s, null, null, null, null) { }

    internal GameModeEngine(AppSettings s, DisplayTuner.IDisplayBackend? displayBackend)
        : this(s, displayBackend, null, null, null) { }

    internal GameModeEngine(AppSettings s, DisplayTuner.IDisplayBackend? displayBackend, ForegroundProbe? probe, TimeProvider? timeProvider)
        : this(s, displayBackend, probe, timeProvider, null) { }

    internal GameModeEngine(AppSettings s, DisplayTuner.IDisplayBackend? displayBackend, ForegroundProbe? probe, TimeProvider? timeProvider, ShutdownHooks? shutdownHooks)
    {
        _s = s;
        _displayBackend = displayBackend ?? DisplayTuner.Win32DisplayBackendInstance;
        _probe = probe ?? new ForegroundProbe();
        _time = timeProvider ?? TimeProvider.System;
        _shutdownHooks = shutdownHooks;
        _cores = new BackgroundCores(s);
        _clients = new ClientDemoter(s);
        // Sobrou de uma sessão interrompida (crash, PC desligado no meio do jogo): devolve o plano de antes, fora da janela.
        if (HasPendingStartupRecovery(s))
            Task.Run(() => { lock (_sync) if (!_disposed && _game == null) ShutdownSessionCore(SessionShutdownReason.StartupRecovery); });
    }

    private static bool HasPendingStartupRecovery(AppSettings s) =>
        s.GameModePrevScheme != null || s.GameModePrevOverlay != null
        || s.Read(x => x.BgCorePids.Count > 0 || x.ClientDemotedPids.Count > 0 || x.GameModePrevRefresh.Count > 0);

    private static bool HasAnyPendingRecovery(AppSettings s) =>
        HasPendingStartupRecovery(s)
        || s.Read(x => x.TweakBackup.ContainsKey("session.epp") || x.QuietRestore != null || x.SuspendedPids.Count > 0 || x.StoppedServices.Count > 0);

    public void SetLibrary(List<LibGame> library)
    {
        var exes = new HashSet<string>(library.Where(g => g.ExePath != null).Select(g => Path.GetFileName(g.ExePath!)), StringComparer.OrdinalIgnoreCase);
        foreach (var p in NvDriverProfiles.Catalog) foreach (var e in p.Exes) exes.Add(e);
        lock (_sync)
        {
            _library = library;
            _libraryExes = exes;
            InvalidateNegativeCache();
        }
    }

    /// <summary>Chamado a cada poucos segundos pela janela.</summary>
    private FrameMonitor? _fm;
    private int _captureId;

    public void Tick(FrameMonitor frames)
    {
        lock (_sync)
        {
            if (_disposed) return;
            try { TickCore(frames); }
            finally
            {
                // Uma gravação por tick, mesmo com vários alvos: o JSON inteiro seria serializado para cada amostrador.
                if (_dirty)
                {
                    _dirty = false;
                    try { _s.Save(); } catch (Exception ex) { Infrastructure.AppLog.Warn("modo jogo", ex); }
                }
            }
        }
    }

    /// <summary>Há PIDs novos para gravar (BgCorePids, ClientDemotedPids). Só é acessado dentro de <see cref="Tick"/>, sob <c>_sync</c>: não precisa de volatile.</summary>
    private bool _dirty;

    private void TickCore(FrameMonitor frames)
    {
        _fm = frames;
        if (_game != null)
        {
            if (GameExited()) { End(); return; }
            var stats = frames.GetStats(_game.Id); // uma leitura por tick: cada uma disputa o lock com o evento de frame
            if (stats is { Fps: > 1 } f) { _fpsSum += f.Fps; _lowSum += f.Low1Fps; _samples++; }
            WatchStandby(stats);
            SampleMemory();
            // Uma leitura da lista por tick, e só se alguém for usá-la: cada amostrador lia a sua (até 4 por tick).
            bool balance = _s.GameModeProBalance && _balancer.Due, eco = EcoOn && _eco.Due, cores = BgOn && _cores.Due, clients = _clients.Due;
            if (balance || eco || cores || clients)
            {
                var snap = GetSnapshot();
                if (balance) _balancer.Sample(snap, _game.Id, IsGameFamily);
                if (eco) _eco.Sample(snap, _game.Id, IsGameFamily); // navegadores e launchers abertos depois do jogo também
                if (cores) { _cores.Sample(snap, _game.Id, IsGameFamily); _dirty |= _cores.LastAppliedCount > 0; }
                if (clients) { _clients.Sample(snap); _dirty |= _clients.LastAppliedCount > 0; } // cliente do LoL/Riot reaberto ou que demorou a subir
            }
            return;
        }
        if (!_s.AutoGameMode) { Status = "Desligado"; return; }
        Status = "Aguardando um jogo abrir…";

        if (ForegroundPid() is not int pid) return;
        if (IsNegativeCached(pid)) return;
        string? process = ForegroundName(pid);
        if (process == null) return; // falha transitória ao ler o nome não entra no cache negativo
        if (!IsGame(pid, process, out string name)) { CacheNegative(pid); return; }
        InvalidateNegativeCache();
        if (_probe.OnGameDetected != null) { _probe.OnGameDetected(pid, process, name); return; }
        // Só agora existe um objeto Process: trocar de janela entre programas comuns não aloca nem abre nada.
        if (OpenGame(pid, process) is Process game) Begin(game, name);
    }

    private void SampleMemory()
    {
        if (_memorySamples.Count >= MaxMemorySamples) return;
        var (total, available) = Optimizer.MemoryStatus();
        if (total > 0) _memorySamples.Add((DateTime.Now, available * 100.0 / total));
    }

    /// <summary>Converte para o relógio dos frames. A precisão é a do tick (3 s), e o classificador considera isso.</summary>
    private List<MemorySample> MemorySamplesFor(List<double> times)
    {
        var list = new List<MemorySample>(_memorySamples.Count);
        if (times.Count == 0) return list;
        foreach (var (at, percent) in _memorySamples) list.Add(new MemorySample(times[0] + (at - _start).TotalMilliseconds, percent));
        return list;
    }

    private List<Infrastructure.ProcessSnapshot>? _snapshotCache;
    private DateTime _snapshotCacheAt;

    /// <summary>Lista de processos do kernel, reaproveitada por 1 s. Lista vazia (o Windows não respondeu) não fica guardada.</summary>
    private List<Infrastructure.ProcessSnapshot> GetSnapshot()
    {
        if (_snapshotCache is { Count: > 0 } && (DateTime.Now - _snapshotCacheAt).TotalSeconds < 1) return _snapshotCache;
        _snapshotCache = Infrastructure.ProcessUtil.Snapshot();
        _snapshotCacheAt = DateTime.Now;
        return _snapshotCache;
    }

    /// <summary>
    /// Clientes, launchers e processos auxiliares que ficam na mesma pasta do jogo (o cliente do LoL, por exemplo, fica em
    /// "Riot Games\League of Legends" junto com o jogo). Nunca são tratados como o jogo: o Modo Jogo espera o jogo de verdade.
    /// </summary>
    internal static bool IsIgnoredLauncherProcess(string name) => NotAGame.IsMatch(name);

    private static readonly Regex NotAGame = new(
        @"^(LeagueClient|LeagueClientUx|LeagueClientUxRender|LeagueCrashHandler\w*|RiotClient\w*|Riot Client|steam|steamwebhelper|" +
        @"EpicGamesLauncher|EpicWebHelper|Battle\.net|Agent|EADesktop|EABackgroundService|EALauncher|upc|UbisoftConnect|GalaxyClient\w*|" +
        @"Overwolf\w*|\w*Launcher\w*|\w*CrashReport\w*|\w*CrashHandler\w*|UnrealCEFSubProcess|CefSharp\.BrowserSubprocess|QtWebEngineProcess|" +
        @"\w*Updater|\w*Setup|unins\d*|vc_redist\w*|DXSETUP|\w*Installer\w*)$", RegexOptions.IgnoreCase);

    // Valorant e LoL: EcoQoS faz parte do perfil, mesmo com as opções desligadas.
    private bool EcoOn => _s.GameModeEcoQos || _profile is AutoProfile.Valorant or AutoProfile.Lol;
    // Em X3D de dois CCDs, nunca pinamos apps de fundo no CCD1: isso acorda o CCD1 estacionado e rouba PPT/boost do CCD0 (V-Cache).
    private bool BgOn => (_s.GameModeBgCores || _profile == AutoProfile.Valorant) && !Infrastructure.CpuTopologySnapshot.Current.HasAsymmetricCache;

    /// <summary>
    /// O jogo fechou? Jogos com anti-cheat kernel (Vanguard, EAC, BattlEye, Ricochet, FACEIT, Javelin): pelo nome do PID em O(1),
    /// sem abrir handle no processo. Os demais: HasExited.
    /// </summary>
    private bool GameExited()
    {
        if (_game == null) return true;
        if (_profile == AutoProfile.Valorant || _gameProtected)
        {
            string? name = Infrastructure.ProcessUtil.NameOf(_game.Id);
            if (!ValorantExited(name, _game.ProcessName)) return false;
            // Sem nome, confirma na lista: lista vazia é o Windows sem responder, e encerrar a sessão por isso seria pior que esperar.
            return name != null || Infrastructure.ProcessUtil.HasExited(Infrastructure.ProcessUtil.Snapshot(), _game.Id, _game.ProcessName);
        }
        try { return _game.HasExited; } catch { return true; }
    }
    private bool _gameProtected;

    /// <summary>Sem nome, o PID não existe mais; com outro nome, foi reaproveitado por outro programa.</summary>
    internal static bool ValorantExited(string? currentName, string gameName) =>
        currentName == null || !currentName.Equals(gameName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Verifica se o caminho pertence ao diretório do jogo (com separador de pasta para não confundir prefixos como "Program Files" e "Program Files (x86)").</summary>
    internal static bool IsPathUnderDir(string? path, string? dir)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(dir)) return false;
        string root = dir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Processo do mesmo jogo (mesma pasta de instalação ou exe conhecido): o ProBalance nunca rebaixa.</summary>
    internal bool IsGameFamily(Process p)
    {
        if (CompetitiveProfiles.IsVanguardProtected(p.ProcessName) || Core.Software.SoftwareKnowledgeDb.IsNeverOpenHandle(p.ProcessName)) return true; // nem o caminho é lido
        if (_libraryExes.Contains(p.ProcessName + ".exe")) return true;
        if (_gameDir == null) return false;
        return IsPathUnderDir(Infrastructure.ProcessUtil.ImagePath(p), _gameDir);
    }

    private string? _gameDir;

    private bool IsGame(int pid, string process, out string name)
    {
        name = "";
        if (NotAGame.IsMatch(process)) return false;
        // Vanguard-safe: o Valorant é reconhecido só pelo nome, sem abrir o processo para ler o caminho.
        if (CompetitiveProfiles.IsVanguardProtected(process))
        {
            if (CompetitiveProfiles.Detect(process) != AutoProfile.Valorant) return false; // VALORANT.exe (inicializador), vgtray…
            name = NvDriverProfiles.ByExe(CompetitiveProfiles.ValorantExe)?.Name ?? "Valorant";
            return true;
        }
        string? path;
        path = _probe.GetImagePath(pid); // sem ler a memória do jogo (anti-cheats registram quem abre o processo com VM_READ)
        string exe = path != null ? Path.GetFileName(path) : process + ".exe";
        if (NvDriverProfiles.ByExe(exe) is { } preset) { name = preset.Name; return true; }
        if (path == null) return false;
        var lib = _library.FirstOrDefault(g => g.InstallDir.Length > 3 && IsPathUnderDir(path, g.InstallDir))
                  ?? _library.FirstOrDefault(g => g.ExePath != null && path.Equals(g.ExePath, StringComparison.OrdinalIgnoreCase));
        if (lib == null) return false;
        name = lib.Name;
        return true;
    }

    /// <summary>
    /// O jogo ganha prioridade de disco alta já nesta sessão? Valorant nunca (o processo não é tocado), LoL não (o perfil
    /// dele não mexe em prioridade) e nem quem o perfil da Biblioteca deixou em prioridade normal.
    /// </summary>
    internal static bool RaisesIo(AutoProfile profile, ProcessPriorityClass priority) =>
        profile is AutoProfile.Cs2 or AutoProfile.Universal && priority != ProcessPriorityClass.Normal;

    private bool _gameIoRaised;
    private ProcessPriorityClass? _gamePriorityBefore, _gamePriorityApplied;

    /// <summary>
    /// Devolve a prioridade de antes da sessão. Se ela não é mais a que o tHg pôs, foi o usuário ou o jogo que mudou, e essa decisão fica.
    /// Devolve true se restaurou.
    /// </summary>
    internal static bool RestorePriority(Process game, ProcessPriorityClass? before, ProcessPriorityClass? applied)
    {
        if (before is not ProcessPriorityClass original || applied is not ProcessPriorityClass ours || original == ours) return false;
        if (game.HasExited) return false;
        game.Refresh(); // Process guarda a última leitura: sem isto, uma mudança feita de fora não apareceria
        if (game.PriorityClass != ours) return false;
        game.PriorityClass = original;
        return true;
    }

    /// <summary>Se o jogo ainda está aberto (o tHg fechou ou a sessão acabou antes dele), devolve prioridade, EcoQoS e disco ao normal.</summary>
    private void RestoreGameProcess()
    {
        bool raised = _gameIoRaised;
        _gameIoRaised = false;
        var before = _gamePriorityBefore;
        var applied = _gamePriorityApplied;
        _gamePriorityBefore = _gamePriorityApplied = null;
        if (_game == null || _profile == AutoProfile.Valorant) return;
        try
        {
            if (_game.HasExited) return;
            RestorePriority(_game, before, applied);
            CpuTopology.ClearPreferredCoresById(_game.Id);
            PowerThrottling.Reset(_game.Id);
            if (raised) ProcessIo.SetIoPriority(_game.Id, 2);
        }
        catch (Exception ex) { Infrastructure.AppLog.Error("modo jogo", ex); }
    }

    private static bool IsAntiCheatProtectedGame(string exeName, string? gameDir) =>
        Core.Software.ProcessPolicyDb.IsAntiCheatGame(exeName, gameDir);

    private void Begin(Process p, string name)
    {
        _profile = CompetitiveProfiles.Detect(p.ProcessName);
        bool vanguard = _profile == AutoProfile.Valorant; // nada abre o processo do jogo nesta sessão
        string? path = vanguard ? null : Infrastructure.ProcessUtil.ImagePath(p);
        string? matchedLibDir = path != null
            ? _library.FirstOrDefault(g => g.InstallDir.Length > 3 && IsPathUnderDir(path, g.InstallDir))?.InstallDir
            : null;
        try { _gameDir = matchedLibDir ?? (path != null ? Path.GetDirectoryName(path) : null); } catch { _gameDir = null; }
        if (_gameDir is { Length: <= 3 }) _gameDir = null; // nunca a raiz de um disco
        string exe = vanguard ? CompetitiveProfiles.ValorantExe : Path.GetFileName(path ?? p.ProcessName + ".exe");
        _gameProtected = vanguard || IsAntiCheatProtectedGame(exe, _gameDir);

        _gameName = name; _start = DateTime.Now; _sessionStartTicks = Stopwatch.GetTimestamp();
        _fpsSum = _lowSum = 0; _samples = 0; _memorySamples.Clear();
        _game = p;
        _activePid = p.Id;
        _sessionActive = true;
        Restore(() =>
        {
            lock (_sessionGate)
            {
                _session?.Dispose();
                _wheaAtStart = 0;
                Volatile.Write(ref _wheaNow, 0);
                _lastNetLatencyMs = null;
                var recorder = new Core.Benchmark.SessionRecorder(Core.Benchmark.SessionStore.Default);
                recorder.Begin(name);
                _session = recorder;
            }
            StartWheaWatcher();
            _ioProbe?.Dispose();
            _ioProbe = new Infrastructure.Intelligence.SessionIoProbe();
        });
        if (_s.IntelligenceNetProbe)
            Restore(() =>
            {
                _net?.Dispose();
                _net = new Infrastructure.Intelligence.SessionNetProbe();
                _net.Start();
            });
        var done = new List<string> { $"perfil {CompetitiveProfiles.Label(_profile)}" };

        // Prioridade: não rebaixa o processo abaixo da prioridade que ele já tem (ex.: IFEO Alta do CS2) e não toca em LoL nem em anti-cheat protegido.
        var profile = vanguard ? null : ProfileFor(p);
        var prio = profile?.Priority switch
        {
            "high" => ProcessPriorityClass.High,
            "normal" when _profile == AutoProfile.Universal && profile.ExePath != null => ProcessPriorityClass.Normal,
            _ => ProcessPriorityClass.AboveNormal
        };
        if (!vanguard && !_gameProtected && _profile != AutoProfile.Lol)
            try
            {
                var before = p.PriorityClass; // antes de mudar: é o que volta no fim da sessão
                if (PriorityRank(prio) > PriorityRank(before))
                {
                    p.PriorityClass = prio;
                    _gamePriorityBefore = before;
                    _gamePriorityApplied = prio;
                    done.Add(prio == ProcessPriorityClass.High ? "prioridade alta" : "prioridade acima do normal");
                }
            }
            catch (Exception ex) { Infrastructure.AppLog.Error("modo jogo", ex); }

        // O registro abaixo só vale na próxima abertura: o disco já fica em prioridade alta nesta sessão quando não há anti-cheat restritivo.
        if (!vanguard && !_gameProtected && RaisesIo(_profile, prio) && ProcessIo.SetIoPriority(p.Id, CompetitiveProfiles.IoHigh))
        {
            _gameIoRaised = true;
            done.Add("prioridade de disco alta");
        }

        // Registro do Windows (IFEO PerfOptions): vale a partir da próxima vez que o jogo abrir, e é o único jeito seguro
        // de dar prioridade a jogos com anti-cheat kernel sem tocar no processo em execução.
        int? ifeoCpu = _profile switch
        {
            AutoProfile.Cs2 or AutoProfile.Valorant => CompetitiveProfiles.CpuHigh,
            AutoProfile.Lol => null,
            _ => profile?.Priority switch { "high" => CompetitiveProfiles.CpuHigh, _ => CompetitiveProfiles.CpuAboveNormal },
        };
        if (_profile != AutoProfile.Lol && CompetitiveProfiles.EnsurePerfOptions(_s, exe, ifeoCpu, CompetitiveProfiles.IoHigh))
            done.Add("prioridade de CPU e disco gravada no Windows (vale na próxima abertura)");
        if (_profile == AutoProfile.Cs2 && path != null && CompetitiveProfiles.EnsureNoFso(_s, path))
            done.Add("sem otimizações de tela cheia (vale na próxima abertura)");
        if (vanguard) done.Add("Vanguard-safe: o processo do jogo não é tocado");
        else if (_gameProtected) done.Add("anti-cheat detectado: ajuste só pelo registro (sem handle ativo)");

        // O plano vem da topologia, nunca do nome da CPU nem do jogo. Núcleo 0 só sai se o usuário pediu (evita punir X3D).
        _plan = Infrastructure.CpuSetPlanner.Plan(Infrastructure.CpuTopologySnapshot.Current,
            new Infrastructure.CpuPlanOptions(_s.GameModeAffinity, _s.GameModeAvoidCpu0, BgOn || _profile == AutoProfile.Lol));
        Infrastructure.AppLog.Info("modo jogo", $"{Infrastructure.CpuTopologySnapshot.Current.Summary}. {_plan.Reason}");
        _cores.UsePlan(_plan);
        _clients.UsePlan(_plan);
        if (!vanguard && !_gameProtected && _plan.RestrictsGame && CpuTopology.SetPreferredCpuSets(p.Id, _plan.GamePreferredCpuSets))
            done.Add($"{_plan.GamePreferredCpuSets.Count} threads preferidos para o jogo");

        // Reserva o limite inteiro da gravação (24 MB): a sessão pode durar horas e a lista nunca cresce no meio do jogo.
        _captureId = _fm?.StartCapture(p.Id, TimeSpan.FromHours(3), 300) ?? 0;

        // Modern Standby: o Windows só aceita o Equilibrado; vai direto ao modo "Melhor desempenho" e devolve o anterior no fim.
        bool x3dParking = WindowsTweaks.IsDualCcdX3D(CpuName) || Infrastructure.CpuTopologySnapshot.Current.HasAsymmetricCache; // o driver da AMD depende do plano Equilibrado
        if (_s.GameModePowerPlan && !x3dParking && PowerPlan.IsModernStandby)
            try
            {
                string prev = PowerPlan.ActiveOverlay();
                if (prev != PowerPlan.BestPerformanceOverlay && PowerPlan.SetBestPerformanceOverlay()) { _prevOverlay = prev; done.Add("modo de energia Melhor desempenho"); }
            }
            catch (Exception ex) { Infrastructure.AppLog.Warn("modo jogo", ex); }
        else if (_s.GameModePowerPlan && !x3dParking)
            try
            {
                string? cur = PowerPlan.Active();
                if (cur != null && !PowerPlan.IsGamingPlan(cur) && PowerPlan.ActivateBest() == "")
                {
                    _prevScheme = cur; done.Add("alto desempenho");
                }
            }
            catch (Exception ex) { Infrastructure.AppLog.Warn("modo jogo", ex); }

        // EPP = 0 no plano ativo durante o jogo: resposta instantânea de boost HWP/CPPC2 sem impedir parking X3D nem C-states ociosos.
        if (_s.GameModePowerPlan)
            Restore(() =>
            {
                if (PowerPlan.Active() is string activeScheme && Infrastructure.PowerApi.ReadAc(activeScheme, SubProcessor, PerfEpp) is int curEpp && curEpp != 0)
                {
                    _prevEppScheme = activeScheme;
                    _prevEppAc = (uint)curEpp;
                    _s.TweakBackup["session.epp"] = $"{activeScheme}|{curEpp}";
                    _s.Save();
                    if (Infrastructure.PowerApi.WriteAc(activeScheme, SubProcessor, PerfEpp, 0))
                        done.Add("EPP em 0% (boost instantâneo)");
                    else
                    {
                        _prevEppScheme = null;
                        _prevEppAc = null;
                        _s.TweakBackup.Remove("session.epp");
                    }
                }
            });

        // Pausa varredura periódica de Wi-Fi em segundo plano durante o jogo (anti-lag-spike).
        if (_wlan.DisableBackgroundScan() > 0) done.Add("varredura Wi-Fi pausada");

        if (_s.GameModeCloseApps)
            try
            {
                var r = Optimizer.CloseApps(Optimizer.ListApps().Where(a => a.Suggested));
                if (r.Closed.Count > 0) done.Add($"fechados: {string.Join(", ", r.Closed)}");
            }
            catch (Exception ex) { Infrastructure.AppLog.Warn("modo jogo", ex); }

        // Só com a RAM quase cheia (< 15% livre) esvazia a memória em espera ao abrir o jogo.
        if (_s.GameModeCleanRam)
            try
            {
                var (total, avail) = Optimizer.MemoryStatus();
                if (total > 0 && avail < total * 0.15 && Optimizer.PurgeStandby()) done.Add("memória em espera liberada (RAM quase cheia)");
            }
            catch (Exception ex) { Infrastructure.AppLog.Warn("modo jogo", ex); }

        // Timer do Windows pedido uma vez por sessão; no Windows 11 limpa IGNORE_TIMER_RESOLUTION e não entra em EcoQoS enquanto segura o timer.
        bool timerOn = _s.Read(x => Core.Performance.TimerMeasurement.TimerAllowed(x.PendingTimerMeasurement, name, x.GameProfiles.GetValueOrDefault(ProfileKey(name))?.TimerResolution));
        bool timerAcquired = false;
        if (_s.GameModeTimer && timerOn && _timer.Acquire(Infrastructure.NativePerfApi.HalfMs) is uint timerNow)
        {
            timerAcquired = true;
            PowerThrottling.SetIgnoreTimerResolution(Environment.ProcessId, false);
            done.Add($"timer em {timerNow / 10000.0:0.0##} ms");
        }
        else if (_s.GameModeTimer && !timerOn) done.Add("sem o timer de 0,5 ms neste jogo");

        if (_s.GameModeQuiet && Notifications.Mute(_s)) done.Add("notificações silenciadas");

        // Monitor na taxa máxima apenas de forma temporária durante a sessão de jogo (sem gravar no Registro).
        if (_s.GameModeMaxRefresh)
            Restore(() => ApplySessionDisplay(done));

        if (!vanguard && !_gameProtected) PowerThrottling.SetEco(p.Id, false);
        // Só põe o tHg em EcoQoS quando NÃO segura timer resolution (senão o Win11 ignora o timer e atrasa a thread ETW!).
        if (EcoOn && !timerAcquired) using (var self = Process.GetCurrentProcess()) PowerThrottling.SetEco(self, true);
        if (EcoOn && _eco.Sample(GetSnapshot(), p.Id, IsGameFamily, force: true) is int eco and > 0) done.Add($"{eco} processo(s) de fundo em modo de eficiência");
        if (BgOn && _cores.Sample(GetSnapshot(), p.Id, IsGameFamily, force: true) is int moved and > 0) { _dirty = true; done.Add($"{moved} processo(s) de fundo em {_plan.BackgroundCpuSets.Count} threads separados"); }
        _clients.SetTargets(_profile switch { AutoProfile.Lol => ClientDemoter.LolClients, AutoProfile.Valorant => ClientDemoter.RiotClients, _ => Array.Empty<string>() });
        if (_clients.HasTargets && _clients.Sample(GetSnapshot(), force: true) is int cl and > 0) { _dirty = true; done.Add($"{cl} processo(s) do cliente da Riot fora do caminho"); }

        if (_s.GameModeServices && GameServices.Stop(_s) is int stopped and > 0) done.Add($"{stopped} serviço(s) de disco pausado(s)");
        if (_s.GameModeSuspend && ProcessPause.Pause(_s, p.Id) is int paused and > 0) done.Add($"{paused} programa(s) pausado(s)");

        Status = $"ATIVO · {name}";
        Notify?.Invoke($"Modo Jogo · {name}", done.Count > 0 ? string.Join(" · ", done) : "Monitorando a sessão");
        Restore(() =>
        {
            if (new Core.Performance.X3dGuardian.SessionNotice().Next(Core.Performance.X3dGuardian.Check(CpuName)) is { } x3dProblem)
                Notify?.Invoke("Jogo no CCD com 3D V-Cache", x3dProblem);
        });
    }

    private const string SubProcessor = "54533251-82be-4824-96c1-47b60b740d00", PerfEpp = "36687f9e-c20a-464f-acd9-5ed52c21a90d";

    private static int PriorityRank(ProcessPriorityClass p) => p switch
    {
        ProcessPriorityClass.Idle => 0,
        ProcessPriorityClass.BelowNormal => 1,
        ProcessPriorityClass.Normal => 2,
        ProcessPriorityClass.AboveNormal => 3,
        ProcessPriorityClass.High => 4,
        ProcessPriorityClass.RealTime => 5,
        _ => 2
    };

    private void StartWheaWatcher()
    {
        StopWheaWatcher();
        try
        {
            var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName, $"*[System[{OcCheck.WheaSelector}]]");
            var w = new System.Diagnostics.Eventing.Reader.EventLogWatcher(q);
            w.EventRecordWritten += (_, e) => { if (e.EventException == null) Interlocked.Increment(ref _wheaNow); };
            w.Enabled = true;
            _wheaWatcher = w;
        }
        catch (Exception ex) { Infrastructure.AppLog.Debug("modo jogo", ex); }
    }

    private void StopWheaWatcher()
    {
        var w = _wheaWatcher;
        _wheaWatcher = null;
        if (w != null) try { w.Enabled = false; w.Dispose(); } catch (Exception ex) { Infrastructure.AppLog.Debug("modo jogo", ex); }
    }

    /// <summary>
    /// Como o ISLC, mas só em aperto extremo (memória livre &lt; 128 MB com &gt; 2 GB em espera e FPS abaixo de 45):
    /// nunca purga em jogos Vulkan/OpenGL sem leitura de FPS nem em jogos travados a 60 FPS para não causar page faults.
    /// </summary>
    private void WatchStandby(FrameStats? frames)
    {
        if (!_s.GameModeCleanRam || (DateTime.Now - _lastPurge).TotalSeconds < 60) return;
        if (frames == null || frames.Fps >= 45) return;
        if (Optimizer.MemoryLists() is not { } m) return;
        if (m.Free < 128L << 20 && m.Standby > 2L << 30)
        {
            _lastPurge = DateTime.Now;
            if (Optimizer.PurgeStandby()) _purges++;
        }
    }

    private GameProfile? ProfileFor(Process p)
    {
        string? path = null;
        path = Infrastructure.ProcessUtil.ImagePath(p);
        if (path == null) return null;
        var lib = _library.FirstOrDefault(g => g.ExePath != null && g.ExePath.Equals(path, StringComparison.OrdinalIgnoreCase))
                  ?? _library.FirstOrDefault(g => g.InstallDir.Length > 3 && path.StartsWith(g.InstallDir, StringComparison.OrdinalIgnoreCase));
        return lib != null ? _s.Read(x => x.GameProfiles.GetValueOrDefault(lib.Key)) : null;
    }

    /// <summary>Uma etapa do fim da sessão que falha não pode impedir as outras nem deixar a sessão "aberta" para sempre.</summary>
    private static void Restore(Action step)
    {
        try { step(); }
        catch (Exception ex) { Infrastructure.AppLog.Error("modo jogo", ex); }
    }

    private void End() => ShutdownSessionCore(SessionShutdownReason.GameExited);

    private void RestoreEppStep()
    {
        if (_prevEppScheme is string sch && _prevEppAc is uint val)
        {
            Infrastructure.PowerApi.WriteAc(sch, SubProcessor, PerfEpp, val);
            _prevEppScheme = null;
            _prevEppAc = null;
        }
        else if (_s.TweakBackup.GetValueOrDefault("session.epp")?.Split('|') is [var bkSch, var bkVal] && uint.TryParse(bkVal, out uint prevEpp))
        {
            Infrastructure.PowerApi.WriteAc(bkSch, SubProcessor, PerfEpp, prevEpp);
        }
        if (_s.TweakBackup.Remove("session.epp")) _s.Save();
    }

    private void ShutdownSessionCore(SessionShutdownReason reason)
    {
        bool recordHistory = reason == SessionShutdownReason.GameExited;
        int restrained = 0;
        var offenders = new List<(string Name, int Strikes)>();
        string? netTarget = null;
        long dropped = 0;
        var times = new List<double>();
        var displayRestoreErrors = new List<string>();
        double minutes = 0;

        try
        {
            Restore(() => (_shutdownHooks?.ReleaseTimer ?? _timer.Release)());
            Restore(() => (_shutdownHooks?.StopWhea ?? StopWheaWatcher)());
            Restore(() => (_shutdownHooks?.RestoreWlan ?? (() => _wlan.RestoreBackgroundScan()))());
            Restore(() => (_shutdownHooks?.RestoreEpp ?? RestoreEppStep)());
            Restore(() => (_shutdownHooks?.RestoreClients ?? (() => _clients.RestoreAll()))()); // primeiro: a tela pós-partida do LoL volta a ter a CPU toda na hora

            if (recordHistory)
            {
                Restore(() => offenders = (_shutdownHooks?.ReadBalancerOffenders ?? _balancer.Offenders)());
                netTarget = _net?.Target;
            }

            Restore(() =>
            {
                if (_shutdownHooks?.DisposeNet is { } hook) hook();
                else { _net?.Dispose(); _net = null; _lastNetLatencyMs = null; }
            });
            Restore(() =>
            {
                if (_shutdownHooks?.DisposeIoProbe is { } hook) hook();
                else { _ioProbe?.Dispose(); _ioProbe = null; }
            });
            Restore(() => restrained = (_shutdownHooks?.RestoreBalancer ?? _balancer.RestoreAll)());
            Restore(() => (_shutdownHooks?.RestoreEco ?? (() => _eco.RestoreAll()))());
            Restore(() => (_shutdownHooks?.RestoreCores ?? (() => _cores.RestoreAll()))());
            Restore(() => (_shutdownHooks?.ResetSelfProcess ?? ResetSelf)());
            Restore(() => (_shutdownHooks?.RestoreGame ?? RestoreGameProcess)());
            Restore(() => (_shutdownHooks?.RestoreNotifications ?? (() => Notifications.Restore(_s)))());
            Restore(() => (_shutdownHooks?.ResumePausedProcesses ?? (() => ProcessPause.ResumeAll(_s)))());
            Restore(() => (_shutdownHooks?.RestartStoppedServices ?? (() => GameServices.Restart(_s)))());

            if (recordHistory)
            {
                Restore(() =>
                {
                    if (_captureId != 0 && _fm != null)
                        times = _fm.StopCapture(_captureId, out dropped);
                    _captureId = 0;
                });
                minutes = (DateTime.Now - _start).TotalMinutes;
            }
            else
            {
                Restore(() =>
                {
                    if (_captureId != 0 && _fm != null)
                        _fm.StopCapture(_captureId, out _);
                    _captureId = 0;
                });
                lock (_sessionGate)
                {
                    _session?.Dispose(); // o app fechando com o jogo aberto: sem arquivo pela metade
                    _session = null;
                }
            }

            Restore(() => displayRestoreErrors.AddRange((_shutdownHooks?.RestoreDisplayRefresh ?? (() => DisplayTuner.RestoreSessionRefresh(_s, _displayBackend)))()));

            if (_prevScheme != null)
            {
                string scheme = _prevScheme;
                _prevScheme = null;
                Restore(() => (_shutdownHooks?.ActivatePowerScheme ?? (s => PowerPlan.Activate(s)))(scheme));
            }
            if (_prevOverlay != null)
            {
                string overlay = _prevOverlay;
                _prevOverlay = null;
                Restore(() => (_shutdownHooks?.SetPowerOverlay ?? (s => PowerPlan.SetOverlay(s)))(overlay));
            }

            if (recordHistory)
            {
                string text = $"{minutes:0} min de jogo";
                if (_samples >= 10 && minutes >= 1)
                {
                    // Com a gravação completa: médias exatas (todos os frames), 0,1% low e engasgos. Sem ela, a média das amostras.
                    var a = times.Count > 600 ? FrameAnalysis.Analyze(_gameName, _start, times, dropped, MemorySamplesFor(times)) : null;
                    // Driver de vídeo e build do Windows: alimentam o aviso de piora depois de uma atualização.
                    (string? Driver, string Os) env = (null, "");
                    try { env = Core.Intelligence.UpdateRegression.Fingerprint(); } catch (Exception ex) { Infrastructure.AppLog.Debug("regressão", ex); }
                    var rec = new GameSessionRecord(_start, _gameName, Math.Round(minutes, 1),
                                                    Math.Round(a?.AvgFps ?? _fpsSum / _samples, 1), Math.Round(a?.Low1Fps ?? _lowSum / _samples, 1),
                                                    _s.TurboAppliedAt is DateTime t && _start >= t,
                                                    Math.Round(a?.Low01Fps ?? 0, 1), a?.Stutters ?? 0,
                                                    env.Driver, env.Os.Length > 0 ? env.Os : null);
                    _s.Mutate(() =>
                    {
                        _s.GameSessions.Insert(0, rec);
                        if (_s.GameSessions.Count > 300) _s.GameSessions.RemoveRange(300, _s.GameSessions.Count - 300);
                    });
                    AfterSessionForTimer(rec);
                    CheckUpdateRegression(rec);
                    _s.Save();
                    text += $" · {rec.AvgFps:0} FPS médio · 1% low {rec.Low1Fps:0}" + (rec.Low01Fps > 0 ? $" · 0,1% {rec.Low01Fps:0} · {rec.Stutters} engasgo(s)" : "");
                    if (a?.Diagnosis is { Verdict: not StutterVerdict.None } diagnosis) text += " · " + diagnosis.Summary;
                }
                // Fora do caminho do resto: sem disco, a sessão só deixa de aparecer no Histórico.
                Core.Benchmark.SessionRecorder? finished;
                lock (_sessionGate) { finished = _session; _session = null; }
                var saved = _s.Read(x => x.GameSessions.FirstOrDefault());
                Restore(() =>
                {
                    bool mine = saved != null && saved.Start == _start;
                    var timeline = finished?.End(times, mine ? saved!.AvgFps : 0, mine ? saved!.Low1Fps : 0, mine ? saved!.Stutters : 0);
                    finished?.Dispose();
                    _lastEnded = new EndedSession(_gameName, ProfileKey(_gameName), _start, timeline, offenders, _gameDir, netTarget);
                });
                if (_purges > 0) text += $" · memória em espera esvaziada {_purges}x";
                if (restrained > 0) text += $" · {restrained} programa(s) de fundo seguraram a CPU e foram rebaixados";
                if (displayRestoreErrors.Count > 0)
                {
                    foreach (var err in displayRestoreErrors) Infrastructure.AppLog.Warn("modo jogo", err);
                    text += " · " + string.Join(" ", displayRestoreErrors);
                }
                _purges = 0;
                string suffix = displayRestoreErrors.Count > 0 ? "" : " · Windows voltou ao normal";
                Notify?.Invoke($"Modo Jogo encerrado · {_gameName}", text + suffix);
            }
            else
            {
                foreach (var err in displayRestoreErrors) Infrastructure.AppLog.Warn("modo jogo", err);
            }
        }
        finally
        {
            var finished = _game;
            _activePid = 0;
            _game = null;
            finished?.Dispose();
            _fgPid = 0;
            _fgName = null;
            InvalidateNegativeCache();
            _gameProtected = false;
            _snapshotCache = null;
            _plan = null;
            _sessionActive = false;
            Status = _s.AutoGameMode && !_disposed ? "Aguardando um jogo abrir…" : "Desligado";
        }
    }

    /// <summary>A sessão que acabou era a da medição do timer: conclui. Senão, se já há sessões para comparar, oferece medir.</summary>
    public event Action<string, string>? TimerMeasurementOffered;

    /// <summary>O mesmo jogo ficou pior (ou melhor) depois de trocar o driver de vídeo ou a build do Windows: avisa uma vez, com os números.</summary>
    private void CheckUpdateRegression(GameSessionRecord rec)
    {
        try
        {
            var all = _s.CopyList(x => x.GameSessions);
            if (Core.Intelligence.UpdateRegression.Check(all, rec) is { } f)
            {
                Infrastructure.AppLog.Info("regressão", $"{f.Title}: {f.Text}");
                Notify?.Invoke(f.Title, f.Text);
            }
        }
        catch (Exception ex) { Infrastructure.AppLog.Debug("regressão", ex); }
    }

    private string ProfileKey(string game) => _library.FirstOrDefault(g => g.Name == game)?.Key ?? game;

    private void AfterSessionForTimer(GameSessionRecord rec)
    {
        string key = ProfileKey(rec.Game);
        if (Core.Performance.TimerMeasurement.Conclude(_s, key, rec) is { } message)
        {
            Infrastructure.AppLog.Info("modo jogo", message);
            Notify?.Invoke($"Modo Jogo encerrado · timer em {rec.Game}", message);
            return;
        }
        bool offer = _s.Read(x => Core.Performance.TimerMeasurement.ShouldOffer(x.PendingTimerMeasurement, x.GameProfiles.GetValueOrDefault(key),
            x.GameSessions.Count(g => g.Game == rec.Game), x.GameModeTimer));
        if (offer) TimerMeasurementOffered?.Invoke(rec.Game, key);
    }

    private void ApplySessionDisplay(List<string> done)
    {
        var res = DisplayTuner.ApplySessionRefresh(_s, _displayBackend);
        done.AddRange(res.AppliedLabels);
        foreach (var err in res.Failures)
            Infrastructure.AppLog.Warn("modo jogo", err);
    }

    internal void ApplySessionDisplayForTest(List<string> done)
    {
        lock (_sync) ApplySessionDisplay(done);
    }

    internal void MarkSessionOpenForTest()
    {
        lock (_sync) _sessionActive = true;
    }

    internal void EndForTest()
    {
        lock (_sync) ShutdownSessionCore(SessionShutdownReason.GameExited);
    }

    private static void ResetSelf()
    {
        try { using var self = Process.GetCurrentProcess(); PowerThrottling.Reset(self); } catch (Exception ex) { Infrastructure.AppLog.Debug("modo jogo", ex); }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            if (_sessionActive || _game != null || HasAnyPendingRecovery(_s))
                ShutdownSessionCore(SessionShutdownReason.EngineDisposed);
            else
                Restore(() => _timer.Release());
            Status = "Desligado";
        }
    }

    private int? ForegroundPid() => _probe.GetForegroundPid();

    private static int? DefaultForegroundPid()
    {
        HWND h = PInvoke.GetForegroundWindow();
        if (h.IsNull) return null;
        PInvoke.GetWindowThreadProcessId(h, out uint pid);
        return pid == 0 || pid == Environment.ProcessId ? null : (int)pid;
    }

    private bool IsNegativeCached(int pid)
    {
        if (_lastNonGamePid != pid) return false;
        if (_time.GetElapsedTime(_lastNonGameAt) >= NegativeCacheTtl)
        {
            InvalidateNegativeCache();
            return false;
        }
        return true;
    }

    private void CacheNegative(int pid)
    {
        _lastNonGamePid = pid;
        _lastNonGameAt = _time.GetTimestamp();
    }

    private void InvalidateNegativeCache()
    {
        _lastNonGamePid = 0;
        _lastNonGameAt = 0;
    }

    /// <summary>Nome do processo da frente, sem abrir o processo. Só consulta o kernel quando a janela da frente muda de processo.</summary>
    private string? ForegroundName(int pid)
    {
        if (pid == _fgPid && _fgName != null) return _fgName;
        string? name = _probe.GetProcessName(pid);
        if (name == null)
        {
            _fgPid = 0;
            _fgName = null;
            return null;
        }
        _fgName = name;
        _fgPid = pid;
        return _fgName;
    }

    /// <summary>
    /// Objeto Process do jogo que acabou de ser identificado. GetProcessById abre o processo para conferir se existe, e o Valorant nunca é aberto:
    /// para ele, a lista do Windows, que não abre nada, com o custo dela só nesse caso.
    /// </summary>
    internal static Process? OpenGame(int pid, string name)
    {
        if (CompetitiveProfiles.IsVanguardProtected(name))
        {
            Process? found = null;
            foreach (var p in Process.GetProcessesByName(name))
                if (p.Id == pid) found = p; else p.Dispose();
            return found;
        }
        try { return Process.GetProcessById(pid); }
        catch (ArgumentException) { return null; } // fechou entre a identificação e aqui
    }

    // Fica guardado enquanto o mesmo processo está na frente; End limpa (o jogo que fechou não volta a ser detectado).
    private int _fgPid;
    private string? _fgName;
}

/// <summary>Plano de energia ativo (powercfg).</summary>
public static class PowerPlan
{
    public const string HighPerformance = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    /// <summary>Desempenho Máximo (Ultimate Performance): tira as micro-economias do Alto desempenho. Só em desktop.</summary>
    public const string Ultimate = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    public const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
    // Configuração escondida "personalidade do plano": 0 economia, 1 desempenho (Alto e Máximo), 2 equilibrado.
    private const string SubNone = "fea3413e-7e05-4911-9a71-700331f1c294", Personality = "245d8541-3943-4422-b025-13a784f679b7";

    private static readonly Regex GuidRx = new(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

    /// <summary>Melhor plano para jogar neste PC: Desempenho Máximo em desktop, Alto desempenho em notebook (o GUID modelo).</summary>
    public static string Best() => GamerAudit.Power().HasBattery ? HighPerformance : Ultimate;

    public static string? Active()
    {
        if (Infrastructure.PowerApi.ActiveScheme() is string native) return native;
        var m = GuidRx.Match(SecurityAudit.Run("powercfg.exe", "/getactivescheme", 10_000).Output);
        return m.Success ? m.Value.ToLowerInvariant() : null;
    }

    /// <summary>Planos existentes: GUID e nome (o nome vem traduzido).</summary>
    public static List<(string Guid, string Name)> List()
    {
        if (Infrastructure.PowerApi.Schemes() is { } native) return native;
        var list = new List<(string, string)>();
        foreach (var line in SecurityAudit.Run("powercfg.exe", "/list", 10_000).Output.Split('\n'))
        {
            var m = Regex.Match(line, GuidRx + @"\s*\((.*?)\)");
            if (m.Success) list.Add((m.Value[..36].ToLowerInvariant(), m.Groups[1].Value.Trim()));
        }
        return list;
    }

    /// <summary>
    /// Acha o plano já existente do tipo pedido (pelo GUID original ou por uma cópia com outro GUID, reconhecida pelo nome).
    /// Muitos PCs têm o Desempenho Máximo com um GUID aleatório, criado por outro programa ou tutorial.
    /// </summary>
    private static string? Find(string template, List<(string Guid, string Name)> plans)
    {
        if (plans.FirstOrDefault(p => p.Guid == template).Guid is string g) return g;
        string rx = template == Ultimate ? @"ultimate|m.ximo|maximum" : @"high perf|alto desempenho";
        return plans.FirstOrDefault(p => Regex.IsMatch(p.Name, rx, RegexOptions.IgnoreCase)).Guid;
    }

    /// <summary>GUID do plano do tipo pedido, criando a cópia do modelo escondido se ainda não existir.</summary>
    private static string? Ensure(string template, List<string> log)
    {
        if (Find(template, List()) is string found) return found;
        if (Infrastructure.PowerApi.DuplicateScheme(template) is string dup) return dup;
        var (code, output) = SecurityAudit.Run("powercfg.exe", $"-duplicatescheme {template}", 15_000);
        var m = GuidRx.Matches(output).Select(x => x.Value.ToLowerInvariant()).FirstOrDefault(x => x != template);
        if (code == 0 && m != null) return m;
        if (Find(template, List()) is string after) return after;
        log.Add($"criar o plano: {output.Trim()}");
        return null;
    }

    /// <summary>O plano é de desempenho (Alto ou Máximo, inclusive cópias e planos de fabricante com essa personalidade)?</summary>
    private static string? ValidGuid(string? guid) =>
        Guid.TryParse(guid, out var parsed) ? parsed.ToString("D") : null;

    public static bool IsGamingPlan(string? guid)
    {
        if (ValidGuid(guid) is not string valid) return false;
        if (valid is HighPerformance or Ultimate) return true;
        var plans = List();
        if (valid == Find(Ultimate, plans) || valid == Find(HighPerformance, plans)) return true;
        if (Infrastructure.PowerApi.ReadAc(valid, SubNone, Personality) is int personality) return personality == 1;
        var hex = GuidRx.Replace(SecurityAudit.Run("powercfg.exe", $"/qh {valid} {SubNone} {Personality}", 10_000).Output, "");
        var v = Regex.Matches(hex, @"0x([0-9a-fA-F]{8})");
        return v.Count >= 2 && Convert.ToInt32(v[^2].Groups[1].Value, 16) == 1;
    }

    /// <summary>Ativa o melhor plano possível (Máximo → Alto desempenho). Devolve "" ou o motivo, com a mensagem do Windows.</summary>
    public static string ActivateBest()
    {
        var log = new List<string>();
        var order = Best() == Ultimate ? new[] { Ultimate, HighPerformance } : new[] { HighPerformance };
        foreach (var template in order)
        {
            if (Ensure(template, log) is not string guid) continue;
            if (Infrastructure.PowerApi.SetActiveScheme(guid) && Active() == guid) return "";
            var (code, output) = SecurityAudit.Run("powercfg.exe", $"/setactive {guid}", 10_000);
            if (code == 0 && Active() == guid) return "";
            log.Add($"ativar {guid}: {output.Trim()} (código {code})");
        }
        // Último recurso: algum plano de desempenho que já exista (de fabricante, por exemplo).
        foreach (var (guid, _) in List())
            if (IsGamingPlan(guid) && (Infrastructure.PowerApi.SetActiveScheme(guid) || SecurityAudit.Run("powercfg.exe", $"/setactive {guid}", 10_000).Code == 0) && Active() == guid)
                return "";
        string modern = !ModernStandby() ? ""
            : " Este PC usa o Modern Standby (suspensão moderna), em que o Windows só aceita o plano Equilibrado. " +
              (SetBestPerformanceOverlay() ? "No lugar dele, o tHg ligou o modo de energia \"Melhor desempenho\", que é o máximo permitido nesse caso."
                                           : "Use o modo de energia \"Melhor desempenho\" em Configurações → Sistema → Energia.");
        return "O Windows recusou o plano de desempenho." + modern + (log.Count > 0 ? " Detalhes: " + string.Join(" · ", log) : "");
    }

    public static bool Activate(string guid)
    {
        if (ValidGuid(guid) is not string valid) return false;
        if (Infrastructure.PowerApi.SetActiveScheme(valid)) return true;
        if ((valid == Ultimate || valid == HighPerformance) && Find(valid, List()) is string found && Infrastructure.PowerApi.SetActiveScheme(found))
            return true;
        if (valid == Ultimate || valid == HighPerformance) return ActivateBest() == "";
        return SecurityAudit.Run("powercfg.exe", $"/setactive {valid}", 10_000).Code == 0;
    }

    /// <summary>Modern Standby (S0 Low Power Idle): planos além do Equilibrado ficam escondidos ou bloqueados.</summary>
    public static bool ModernStandby()
    {
        if (Infrastructure.PowerApi.IsModernStandby() is bool native) return native;
        string o = SecurityAudit.Run("powercfg.exe", "/a", 10_000).Output.Replace("\r", "");
        int cut = o.IndexOf("\n\n", StringComparison.Ordinal);
        return (cut > 0 ? o[..cut] : o).Contains("S0", StringComparison.Ordinal);
    }

    public static bool SetBestPerformanceOverlay() => SetOverlay(BestPerformanceOverlay);

    public const string BestPerformanceOverlay = "ded574b5-45a0-4f42-8737-46345c09c238";
    /// <summary>Overlay "Equilibrado" (o padrão: nenhum overlay).</summary>
    private const string NoOverlay = "00000000-0000-0000-0000-000000000000";

    public static bool SetOverlay(string guid)
    {
        if (ValidGuid(guid) is not string valid) return false;
        return Infrastructure.PowerApi.SetActiveOverlayScheme(valid) || SecurityAudit.Run("powercfg.exe", $"/overlaysetactive {valid}", 10_000).Code == 0;
    }

    /// <summary>Modern Standby lido uma vez só (não muda com o PC ligado).</summary>
    public static bool IsModernStandby => _modern ??= ModernStandby();
    private static bool? _modern;

    /// <summary>Modo de energia atual direto pela API nativa, com fallback no registro.</summary>
    public static string ActiveOverlay()
    {
        if (Infrastructure.PowerApi.GetActiveOverlayScheme() is { Length: 36 } gNative) return gNative.ToLowerInvariant();
        bool battery = GamerAudit.Power().OnBattery;
        using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes");
        return (k?.GetValue(battery ? "ActiveOverlayDcPowerScheme" : "ActiveOverlayAcPowerScheme") as string)?.ToLowerInvariant() is { Length: 36 } g ? g : NoOverlay;
    }
}

public enum CpuTopologyKind
{
    Uniform = 0,
    AsymmetricL3 = 1,
    HybridPE = 2,
    UnsupportedMultiGroup = 3,
}

public sealed record CpuTopologyClassification(
    CpuTopologyKind Kind,
    ulong? PreferredMask,
    int GroupCount,
    int PreferredCount,
    ulong PreferredCacheBytes)
{
    public bool IsHybrid => Kind == CpuTopologyKind.HybridPE;
    public bool HasAsymmetricCache => Kind == CpuTopologyKind.AsymmetricL3;
    public bool IsMultiGroupUnsupported => Kind == CpuTopologyKind.UnsupportedMultiGroup;

    public string FormatDescription() => Kind switch
    {
        CpuTopologyKind.AsymmetricL3 => FormattableString.Invariant($"núcleos com 3D V-Cache ({PreferredCacheBytes >> 20} MB de L3)"),
        CpuTopologyKind.HybridPE => FormattableString.Invariant($"só núcleos P ({PreferredCount} núcleos)"),
        CpuTopologyKind.UnsupportedMultiGroup => FormattableString.Invariant($"CPU com {GroupCount} grupos de processadores (não suportada na seleção de máscara única)"),
        _ => "",
    };
}

/// <summary>
/// Topologia da CPU para o Modo Jogo: núcleos que rendem mais em jogos. Ryzen X3D de dois CCDs: o CCD com o L3 maior
/// (3D V-Cache). Intel híbrido (12ª geração em diante): os núcleos P (classe de eficiência mais alta).
/// Em CPUs comuns não há o que escolher e devolve null.
/// </summary>
public static unsafe class CpuTopology
{
    private static readonly Lazy<CpuTopologyClassification> _classification = new(ClassifyCurrent);
    public static CpuTopologyClassification Classification => _classification.Value;
    /// <summary>CPU com núcleos P e E (Intel 12ª geração ou mais nova, Core Ultra).</summary>
    public static bool IsHybrid => _classification.Value.IsHybrid;

    public static ulong? GameCoresMask(out string what)
    {
        var c = ClassifyCurrent();
        what = c.FormatDescription();
        return c.PreferredMask;
    }

    private static CpuTopologyClassification ClassifyCurrent()
    {
        uint len = 0;
        PInvoke.GetLogicalProcessorInformationEx(LOGICAL_PROCESSOR_RELATIONSHIP.RelationAll, null, &len);
        if (len == 0) return new(CpuTopologyKind.Uniform, null, 0, 0, 0);
        byte* buf = (byte*)NativeMemory.Alloc(len);
        try
        {
            if (!PInvoke.GetLogicalProcessorInformationEx(LOGICAL_PROCESSOR_RELATIONSHIP.RelationAll, (SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX*)buf, &len))
                return new(CpuTopologyKind.Uniform, null, 0, 0, 0);
            return ClassifyBuffer(new ReadOnlySpan<byte>(buf, (int)len));
        }
        finally { NativeMemory.Free(buf); }
    }

    internal static CpuTopologyClassification ClassifyBuffer(ReadOnlySpan<byte> buf)
    {
        var l3 = new List<(ushort Group, ulong Size, ulong Mask)>();
        var cores = new List<(ushort Group, byte Eff, ulong Mask)>();
        for (int off = 0; off + 8 <= buf.Length;)
        {
            int rel = BitConverter.ToInt32(buf[off..]);
            int size = BitConverter.ToInt32(buf[(off + 4)..]);
            if (size <= 0 || off + size > buf.Length) break;
            if (rel == 0 && size >= 48) // RelationProcessorCore: Flags@8, EfficiencyClass@9, GroupMask@32 (Mask, Group@40)
            {
                ushort group = BitConverter.ToUInt16(buf[(off + 40)..]);
                cores.Add((group, buf[off + 9], BitConverter.ToUInt64(buf[(off + 32)..])));
            }
            else if (rel == 2 && size >= 56 && buf[off + 8] == 3) // RelationCache nível 3: CacheSize@12, GroupMask@40 (Mask, Group@48)
            {
                ushort group = BitConverter.ToUInt16(buf[(off + 48)..]);
                l3.Add((group, BitConverter.ToUInt32(buf[(off + 12)..]), BitConverter.ToUInt64(buf[(off + 40)..])));
            }
            off += size;
        }
        return Classify(cores, l3);
    }

    internal static CpuTopologyClassification Classify(
        IReadOnlyList<(ushort Group, byte Eff, ulong Mask)> cores,
        IReadOnlyList<(ushort Group, ulong Size, ulong Mask)> l3)
    {
        int groupCount = cores.Select(c => c.Group).Concat(l3.Select(c => c.Group)).Distinct().Count();
        if (groupCount > 1)
            return new(CpuTopologyKind.UnsupportedMultiGroup, null, groupCount, 0, 0);

        ulong all = 0;
        foreach (var c in cores)
            if (c.Group == 0) all |= c.Mask;

        var g0L3 = l3.Where(c => c.Group == 0).ToList();
        if (g0L3.Count > 1 && g0L3.Select(c => c.Size).Distinct().Count() > 1)
        {
            var big = g0L3.OrderByDescending(c => c.Size).First();
            ulong? mask = big.Mask != all ? big.Mask : null;
            return new(CpuTopologyKind.AsymmetricL3, mask, groupCount, 0, big.Size);
        }

        var g0Cores = cores.Where(c => c.Group == 0).ToList();
        if (g0Cores.Select(c => c.Eff).Distinct().Count() > 1)
        {
            byte top = g0Cores.Max(c => c.Eff);
            ulong mask = 0;
            int count = 0;
            foreach (var c in g0Cores)
            {
                if (c.Eff == top)
                {
                    mask |= c.Mask;
                    count++;
                }
            }
            return new(CpuTopologyKind.HybridPE, mask != all ? mask : null, groupCount, count, 0);
        }

        return new(CpuTopologyKind.Uniform, null, groupCount, 0, 0);
    }

    /// <summary>
    /// Núcleos preferidos por CPU Sets (SetProcessDefaultCpuSets): o Windows agenda o jogo nesses núcleos, mas ainda pode
    /// usar os outros se faltar. É o que o driver de 3D V-Cache da AMD e o Process Lasso usam. false = o Windows não aceitou.
    /// </summary>
    public static bool SetPreferredCores(System.Diagnostics.Process p, ulong mask) => SetPreferredCoresById(p.Id, mask);

    /// <summary>Versão sem limite de 64 threads/grupo: passa os CpuSetIds diretamente para SetProcessDefaultCpuSets.</summary>
    public static bool SetPreferredCpuSets(int pid, IReadOnlyList<Infrastructure.LogicalCpu> cpus)
    {
        if (cpus.Count == 0) return false;
        uint[] ids = new uint[cpus.Count];
        for (int i = 0; i < cpus.Count; i++) ids[i] = cpus[i].CpuSetId;
        try
        {
            return Infrastructure.ProcessUtil.WithHandle(pid, Infrastructure.ProcessUtil.SetLimitedInformation, h =>
            {
                fixed (uint* a = ids) return (bool)PInvoke.SetProcessDefaultCpuSets(new HANDLE(h), a, (uint)ids.Length);
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Infrastructure.AppLog.Debug("modo jogo", ex);
            return false;
        }
    }

    /// <summary>Tira os núcleos preferidos: o processo volta a poder rodar em qualquer núcleo. Afinidade não desfaz CPU Sets.</summary>
    public static bool ClearPreferredCoresById(int pid) =>
        Infrastructure.ProcessUtil.WithHandle(pid, Infrastructure.ProcessUtil.SetLimitedInformation, h => PInvoke.SetProcessDefaultCpuSets(new HANDLE(h), null, 0));

    /// <summary>O processo tem núcleos preferidos definidos? Sem conseguir ler, responde false.</summary>
    public static bool HasPreferredCores(int pid)
    {
        bool present = false;
        // Sem buffer: com CPU Sets definidos, a chamada falha com 122 e informa quantos são; sem nenhum, dá certo com 0.
        Infrastructure.ProcessUtil.WithHandle(pid, Infrastructure.ProcessUtil.QueryLimited, h =>
        {
            bool ok = GetProcessDefaultCpuSets(h, null, 0, out uint needed);
            present = PreferredCoresPresent(ok, Marshal.GetLastWin32Error(), needed);
            return true;
        });
        return present;
    }

    private const int ErrorInsufficientBuffer = 122;

    /// <summary>Qualquer falha além de "buffer insuficiente" (acesso negado, processo fechado) não diz nada sobre o processo: é "não".</summary>
    internal static bool PreferredCoresPresent(bool succeeded, int lastError, uint needed) =>
        (succeeded || lastError == ErrorInsufficientBuffer) && needed > 0;

    /// <summary>Igual a SetPreferredCores, pelo PID e com handle mínimo. Os ids vêm da topologia já lida: o Windows não é consultado a cada aplicação.</summary>
    public static bool SetPreferredCoresById(int pid, ulong mask)
    {
        uint[] ids = CpuSetIdsFor(Infrastructure.CpuTopologySnapshot.Current.Cpus, mask);
        if (ids.Length == 0) return false;
        try
        {
            // Handle mínimo, fechado em seguida: pode ser o jogo (ver ProcessUtil.WithHandle).
            return Infrastructure.ProcessUtil.WithHandle(pid, Infrastructure.ProcessUtil.SetLimitedInformation, h =>
            {
                fixed (uint* a = ids) return (bool)PInvoke.SetProcessDefaultCpuSets(new HANDLE(h), a, (uint)ids.Length);
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Infrastructure.AppLog.Debug("modo jogo", ex);
            return false;
        }
    }

    /// <summary>Ids de CPU Set dos processadores lógicos do grupo 0 que estão na máscara.</summary>
    internal static uint[] CpuSetIdsFor(IReadOnlyList<Infrastructure.LogicalCpu> cpus, ulong mask)
    {
        var ids = new List<uint>(cpus.Count);
        foreach (var c in cpus)
            if (c.Group == 0 && c.Index < 64 && (mask & (1UL << c.Index)) != 0) ids.Add(c.CpuSetId);
        return ids.ToArray();
    }

    // Metadado do Windows omite SetLastError = true em GetProcessDefaultCpuSets; fica à mão para ler ERROR_INSUFFICIENT_BUFFER (122).
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessDefaultCpuSets(IntPtr process, uint* cpuSetIds, uint count, out uint required);
}

/// <summary>Caches de shaders do DirectX e dos drivers. Depois de atualizar o driver, caches velhos causam engasgos.</summary>
public static class ShaderCache
{
    public static List<string> Folders()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string localLow = Path.Combine(Path.GetDirectoryName(local)!, "LocalLow");
        return new[]
        {
            Path.Combine(local, "D3DSCache"),
            Path.Combine(local, @"NVIDIA\DXCache"), Path.Combine(local, @"NVIDIA\GLCache"),
            Path.Combine(localLow, @"NVIDIA\PerDriverVersion\DXCache"), Path.Combine(localLow, @"NVIDIA\PerDriverVersion\GLCache"),
            Path.Combine(local, @"AMD\DxCache"), Path.Combine(local, @"AMD\DxcCache"), Path.Combine(local, @"AMD\VkCache"), Path.Combine(local, @"AMD\GLCache"),
            Path.Combine(localLow, @"AMD\DxCache"),
            Path.Combine(local, @"Intel\ShaderCache"), Path.Combine(localLow, @"Intel\DXCache"), Path.Combine(localLow, @"Intel\ShaderCache"),
        }.Where(Directory.Exists).ToList();
    }

    public static long Size() => Folders().Sum(d =>
    {
        try { return new DirectoryInfo(d).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Sum(f => f.Length); }
        catch { return 0L; }
    });

    /// <summary>Apaga o conteúdo das pastas (arquivos em uso ficam). Devolve os bytes liberados.</summary>
    public static long Clean() => Clean(Folders());

    private static readonly EnumerationOptions OneLevel = new()
    {
        RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
    };

    /// <summary>
    /// As pastas ficam no perfil do usuário: um programa sem privilégio pode trocar uma subpasta por um atalho (junction) no meio da
    /// limpeza, e o tHg, como administrador, apagaria o que está do outro lado. Por isso a descida é manual, e cada subpasta é
    /// conferida na hora, logo antes de apagar os arquivos dela. Pasta recusada fica de fora, com tudo que há dentro.
    /// </summary>
    internal static long Clean(IEnumerable<string> folders)
    {
        long freed = 0;
        foreach (var root in folders)
        {
            var pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(root));
            while (pending.Count > 0)
            {
                var dir = pending.Pop();
                try
                {
                    dir.Refresh();
                    if ((dir.Attributes & FileAttributes.ReparsePoint) != 0 || DduCleaner.PassesThroughReparse(dir.FullName)) continue;
                    foreach (var f in dir.EnumerateFiles("*", OneLevel))
                        try { long l = f.Length; f.Delete(); freed += l; } catch (Exception ex) { Infrastructure.AppLog.Debug("modo jogo", ex); }
                    foreach (var sub in dir.EnumerateDirectories("*", OneLevel)) pending.Push(sub);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    Infrastructure.AppLog.Debug("modo jogo", ex);
                }
            }
        }
        return freed;
    }
}

/// <summary>
/// O que é preciso para desfazer um ajuste em um programa de fundo. Só dados: um objeto Process guardado seguraria um handle do
/// Windows durante a partida inteira. Sem handle, o PID pode ser reaproveitado: quem restaura confere o nome antes de mexer.
/// </summary>
internal readonly record struct AdjustedProcess(int Pid, string Name, IntPtr PreviousAffinity, bool PriorityChanged);

/// <summary>
/// Como o ProBalance do Process Lasso: durante o jogo, um programa de fundo que passa de 10% da CPU por duas leituras
/// seguidas (6 s) vai para prioridade "abaixo do normal" e volta ao normal quando o jogo fecha. Não muda nada que já
/// esteja em outra prioridade, nem sistema, anti-cheat, áudio, gravação e transmissão (OBS), nem o próprio jogo.
/// </summary>
public sealed class BackgroundBalancer
{
    private static readonly FrozenSet<string> Never = new[]
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost", "dwm", "explorer",
        "audiodg", "MsMpEng", "SecurityHealthService", "fontdrvhost", "ctfmon", "sihost", "ShellExperienceHost", "StartMenuExperienceHost",
        "tHgOptimization", "obs64", "obs32", "obs", "Streamlabs OBS", "XSplit.Core", "nvcontainer", "NVIDIA Share", "NVDisplay.Container",
        "RadeonSoftware", "AMDRSServ", "vgc", "vgtray", "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService", "FACEIT", "faceitservice",
        "Discord", "steam", "steamwebhelper", "EpicGamesLauncher", "RiotClientServices",
        // Valorant/Vanguard nunca são abertos; os clientes do LoL/Riot ficam com o ClientDemoter (perfis automáticos).
        "VALORANT", "VALORANT-Win64-Shipping", "vgm", "LeagueClientUx", "LeagueClientUxRender", "RiotClientUx", "RiotClientUxRender",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<int, (TimeSpan Cpu, int Strikes)> _last = new();
    private readonly Dictionary<int, AdjustedProcess> _restrained = new();
    private readonly HashSet<int> _seen = new();
    // Já avaliados e fora do alcance nesta sessão (acesso negado, jogo, outra prioridade): não são abertos de novo a cada 3 s.
    private readonly HashSet<int> _skip = new();
    private DateTime _lastSample;

    // Quem passou de 10% da CPU em alguma leitura desta sessão, e quantas vezes: evidência para o diagnóstico. Limitado, só nomes.
    private const int MaxOffenders = 32;
    private readonly Dictionary<string, int> _offenders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Programas de fundo que seguraram a CPU por duas leituras seguidas ou mais nesta sessão (nome, leituras acima de 10%).</summary>
    public List<(string Name, int Strikes)> Offenders() => _offenders.Where(o => o.Value >= 2).Select(o => (o.Key, o.Value)).OrderByDescending(o => o.Value).ToList();

    /// <summary>Como um processo é aberto depois de atingir o limite (os testes contam as aberturas).</summary>
    internal Func<int, System.Diagnostics.Process> Open { get; set; } = System.Diagnostics.Process.GetProcessById;

    /// <summary>Já passou o intervalo da próxima leitura? O Modo Jogo só pede a lista de processos se alguém for usar.</summary>
    internal bool Due => (DateTime.Now - _lastSample).TotalSeconds >= 3;

    public void Sample(List<Infrastructure.ProcessSnapshot> snapshot, int gamePid, Func<System.Diagnostics.Process, bool>? protect = null)
    {
        if (!Due) return;
        if (snapshot.Count == 0) return; // sem _lastSample novo: a próxima leitura ainda compara com o intervalo certo
        double secs = _lastSample == default ? 0 : (DateTime.Now - _lastSample).TotalSeconds;
        _lastSample = DateTime.Now;
        Evaluate(snapshot, gamePid, secs, protect);
    }

    /// <summary>
    /// Tempo de CPU vem da lista do kernel, sem abrir ninguém: ler Process.TotalProcessorTime em processos protegidos lançava
    /// dezenas de exceções a cada 3 s, em pleno jogo. Só quem passou do limite é aberto, e só uma vez por sessão.
    /// </summary>
    internal void Evaluate(List<Infrastructure.ProcessSnapshot> snapshot, int gamePid, double secs, Func<System.Diagnostics.Process, bool>? protect)
    {
        double capacity = Environment.ProcessorCount * secs * 1000; // ms de CPU disponíveis no intervalo
        // Em CPUs de 16+ threads (ex.: 32 threads), um único núcleo em 100% soma ~3,1% do total: usa limiar por núcleo (<= 10%).
        double threshold = Math.Min(0.10, 1.5 / Math.Max(1, Environment.ProcessorCount));
        _seen.Clear();
        foreach (var snap in snapshot)
        {
            _seen.Add(snap.Pid);
            if (snap.Pid == gamePid || snap.Pid <= 4 || Never.Contains(snap.Name) || CompetitiveProfiles.IsVanguardProtected(snap.Name)
                || Core.Software.SoftwareKnowledgeDb.IsNeverKill(snap.Name) || Core.Software.SoftwareKnowledgeDb.IsNeverOpenHandle(snap.Name)
                || _skip.Contains(snap.Pid)) continue;
            var cpu = TimeSpan.FromTicks(snap.TotalTime100ns);
            if (_last.TryGetValue(snap.Pid, out var prev) && capacity > 0)
            {
                double share = (cpu - prev.Cpu).TotalMilliseconds / capacity;
                if (_restrained.ContainsKey(snap.Pid))
                {
                    int cool = share < threshold * 0.5 ? prev.Strikes + 1 : 0;
                    _last[snap.Pid] = (cpu, cool);
                    if (cool >= 5) RestoreOne(snap.Pid); // ~15 s calmo: devolve prioridade (ProBalance real)
                    continue;
                }
                int strikes = share > threshold ? prev.Strikes + 1 : 0;
                _last[snap.Pid] = (cpu, strikes);
                if (strikes > 0 && (_offenders.Count < MaxOffenders || _offenders.ContainsKey(snap.Name)))
                    _offenders[snap.Name] = _offenders.GetValueOrDefault(snap.Name) + 1;
                if (strikes >= 2) Restrain(snap, protect);
            }
            else _last[snap.Pid] = (cpu, 0);
        }
        // Remover durante a enumeração é permitido no Dictionary desde o .NET Core 3.0.
        foreach (int pid in _last.Keys) if (!_seen.Contains(pid)) _last.Remove(pid);
        foreach (int pid in _restrained.Keys) if (!_seen.Contains(pid)) _restrained.Remove(pid);
        _skip.IntersectWith(_seen); // PID que sumiu pode voltar como outro programa
    }

    private void Restrain(in Infrastructure.ProcessSnapshot snap, Func<System.Diagnostics.Process, bool>? protect)
    {
        System.Diagnostics.Process? p = null;
        try
        {
            // Sondar antes evita a Win32Exception das propriedades de Process quando o Windows nega o acesso.
            if (!Infrastructure.ProcessUtil.CanOpen(snap.Pid, Infrastructure.ProcessUtil.QueryInformation | Infrastructure.ProcessUtil.SetInformation)) { _skip.Add(snap.Pid); return; }
            p = Open(snap.Pid);
            if (p.PriorityClass != System.Diagnostics.ProcessPriorityClass.Normal || protect?.Invoke(p) == true)
            { _skip.Add(snap.Pid); return; }
            p.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;
            ProcessIo.SetIoPriority(snap.Pid, 1);      // disco: baixa (com handle mínimo)
            ProcessIo.SetPagePriority(snap.Pid, 2);    // memória: baixa (sai primeiro da RAM se faltar)
            _restrained[snap.Pid] = new AdjustedProcess(snap.Pid, p.ProcessName, IntPtr.Zero, PriorityChanged: true);
            _last[snap.Pid] = (_last[snap.Pid].Cpu, 0);
        }
        catch { _skip.Add(snap.Pid); }
        finally { p?.Dispose(); }
    }

    private void RestoreOne(int pid)
    {
        if (!_restrained.Remove(pid, out var adjusted)) return;
        try
        {
            using var p = Open(adjusted.Pid);
            if (!p.ProcessName.Equals(adjusted.Name, StringComparison.OrdinalIgnoreCase)) return;
            if (p.PriorityClass == System.Diagnostics.ProcessPriorityClass.BelowNormal) p.PriorityClass = System.Diagnostics.ProcessPriorityClass.Normal;
            ProcessIo.SetIoPriority(adjusted.Pid, 2);
            ProcessIo.SetPagePriority(adjusted.Pid, 5);
        }
        catch (Exception ex) { Infrastructure.AppLog.Debug("modo jogo", ex); }
    }

    /// <summary>Devolve a prioridade normal a todos que foram rebaixados. Retorna quantos eram.</summary>
    public int RestoreAll()
    {
        int n = _restrained.Count;
        foreach (var adjusted in _restrained.Values)
        {
            try
            {
                using var p = Open(adjusted.Pid); // sumiu: ArgumentException, nada a restaurar
                if (!p.ProcessName.Equals(adjusted.Name, StringComparison.OrdinalIgnoreCase)) continue; // PID reaproveitado por outro programa
                if (p.PriorityClass == System.Diagnostics.ProcessPriorityClass.BelowNormal) p.PriorityClass = System.Diagnostics.ProcessPriorityClass.Normal;
                ProcessIo.SetIoPriority(adjusted.Pid, 2);
                ProcessIo.SetPagePriority(adjusted.Pid, 5);
            }
            catch (Exception ex) { Infrastructure.AppLog.Debug("modo jogo", ex); }
        }
        _restrained.Clear(); _last.Clear(); _skip.Clear(); _offenders.Clear(); _lastSample = default;
        return n;
    }
}

/// <summary>
/// EcoQoS (modo de eficiência do Gerenciador de Tarefas) nos programas de fundo pesados enquanto o jogo roda: navegadores,
/// launchers e Discord passam a rodar com clock baixo e nos núcleos econômicos (híbridos), sobrando CPU e energia para o jogo.
/// Quando o jogo fecha, cada um volta para o controle normal do Windows. Os filhos (abas do navegador, webhelpers) entram
/// pelo nome do executável; processos da pasta do jogo nunca entram.
/// </summary>
public sealed class BackgroundEcoQos
{
    private static readonly FrozenSet<string> Targets = new[]
    {
        "chrome", "msedge", "firefox", "opera", "opera_gx", "brave", "vivaldi",
        "steam", "steamwebhelper", "EpicGamesLauncher", "EpicWebHelper", "Battle.net", "EADesktop", "EABackgroundService",
        "upc", "UbisoftConnect", "GalaxyClient", "GalaxyClient Helper", "Discord", "Spotify", "msedgewebview2",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<int, AdjustedProcess> _applied = new();
    // Avaliados e fora do alcance nesta sessão (acesso negado, pasta do jogo): não são abertos de novo a cada 10 s.
    private readonly HashSet<int> _skip = new();
    private readonly HashSet<int> _alivePids = new();
    private DateTime _lastSample;

    /// <summary>Como um alvo é aberto (os testes contam as aberturas).</summary>
    internal Func<int, System.Diagnostics.Process> Open { get; set; } = System.Diagnostics.Process.GetProcessById;

    /// <summary>Já passou o intervalo da próxima leitura?</summary>
    internal bool Due => (DateTime.Now - _lastSample).TotalSeconds >= 10;

    /// <summary>Aplica o EcoQoS nos alvos ainda não marcados (a cada 10 s no máximo). Retorna quantos entraram agora.</summary>
    public int Sample(List<Infrastructure.ProcessSnapshot> snapshot, int gamePid, Func<System.Diagnostics.Process, bool>? protect = null, bool force = false)
    {
        if (!force && !Due) return 0;
        _lastSample = DateTime.Now;
        return Apply(snapshot, gamePid, protect);
    }

    /// <summary>Filtra pelo nome na lista do kernel: só os alvos ainda não marcados chegam a ser abertos.</summary>
    internal int Apply(List<Infrastructure.ProcessSnapshot> snapshot, int gamePid, Func<System.Diagnostics.Process, bool>? protect)
    {
        if (snapshot.Count == 0) return 0;
        if (_skip.Count > 0)
        {
            _alivePids.Clear();
            for (int i = 0; i < snapshot.Count; i++) _alivePids.Add(snapshot[i].Pid);
            _skip.IntersectWith(_alivePids);
        }
        int n = 0;
        foreach (var snap in snapshot)
        {
            if (snap.Pid == gamePid || _applied.ContainsKey(snap.Pid) || _skip.Contains(snap.Pid)
                || !Core.Software.ProcessPolicyDb.EcoQosTargets.Contains(snap.Name)
                || Core.Software.ProcessPolicyDb.IsNeverEcoQos(snap.Name)
                || CompetitiveProfiles.IsVanguardProtected(snap.Name)) continue;
            System.Diagnostics.Process? p = null;
            try
            {
                if (!Infrastructure.ProcessUtil.CanOpen(snap.Pid, Infrastructure.ProcessUtil.QueryLimited)) { _skip.Add(snap.Pid); continue; }
                p = Open(snap.Pid);
                if (protect?.Invoke(p) == true || !PowerThrottling.SetEco(snap.Pid, true)) { _skip.Add(snap.Pid); continue; }
                _applied[snap.Pid] = new AdjustedProcess(snap.Pid, p.ProcessName, IntPtr.Zero, PriorityChanged: false);
                n++;
            }
            catch { _skip.Add(snap.Pid); }
            finally { p?.Dispose(); }
        }
        return n;
    }

    /// <summary>Devolve todos ao controle automático do Windows. Retorna quantos eram.</summary>
    public int RestoreAll()
    {
        int n = _applied.Count;
        foreach (var adjusted in _applied.Values)
        {
            try
            {
                using var p = Open(adjusted.Pid); // sumiu: ArgumentException, nada a restaurar
                if (p.ProcessName.Equals(adjusted.Name, StringComparison.OrdinalIgnoreCase)) PowerThrottling.Reset(adjusted.Pid); // senão, PID reaproveitado
            }
            catch (Exception ex) { Infrastructure.AppLog.Debug("modo jogo", ex); }
        }
        _applied.Clear(); _skip.Clear(); _lastSample = default;
        return n;
    }
}

/// <summary>
/// Programas de fundo (Discord, navegadores, Spotify, Steam/Epic) com preferência pelos threads de fundo do plano de CPU e prioridade
/// "abaixo do normal" enquanto o jogo roda. Sempre por CPU Sets: o Windows ainda usa os outros núcleos se aqueles saturarem. Só mexe em quem está com todos os núcleos e prioridade
/// normal (ou já rebaixado pelo ProBalance), e cada um volta à afinidade e à prioridade de antes quando o jogo fecha.
/// Os PIDs ficam salvos: se o tHg fechar no meio, a próxima abertura devolve todos os núcleos a eles.
/// </summary>
public sealed class BackgroundCores
{
    private static readonly FrozenSet<string> Targets = new[]
    {
        "Discord", "chrome", "msedge", "msedgewebview2", "steamwebhelper", "Spotify", "EpicGamesLauncher",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly AppSettings _s;
    private readonly Dictionary<int, AdjustedProcess> _applied = new();
    // Avaliados e fora do alcance nesta sessão (acesso negado, pasta do jogo, afinidade do usuário): não são abertos de novo a cada 10 s.
    private readonly HashSet<int> _skip = new();
    private readonly HashSet<int> _alivePids = new();
    private DateTime _lastSample;

    /// <summary>Como um alvo é aberto (os testes contam as aberturas).</summary>
    internal Func<int, Process> Open { get; set; } = Process.GetProcessById;

    private Infrastructure.CpuSetPlan? _plan;

    public BackgroundCores(AppSettings s) => _s = s;

    /// <summary>Plano da sessão. Sem threads de fundo nele, nenhum programa é tocado.</summary>
    public void UsePlan(Infrastructure.CpuSetPlan plan) => _plan = plan;

    private ulong BackgroundMask => (_plan ?? Infrastructure.CpuSetPlanner.Plan(Infrastructure.CpuTopologySnapshot.Current, new(false, false, true))).BackgroundMask;

    /// <summary>Já passou o intervalo da próxima leitura?</summary>
    internal bool Due => (DateTime.Now - _lastSample).TotalSeconds >= 10;

    /// <summary>Prende os alvos ainda não presos (a cada 10 s no máximo). Retorna quantos entraram agora.</summary>
    public int Sample(List<Infrastructure.ProcessSnapshot> snapshot, int gamePid, Func<Process, bool>? protect = null, bool force = false)
    {
        LastAppliedCount = 0; // sem Apply nesta rodada, nada novo a gravar
        if (!force && !Due) return 0;
        _lastSample = DateTime.Now;
        ulong mask = BackgroundMask;
        if (mask == 0) return 0;
        return Apply(snapshot, gamePid, mask, Infrastructure.NativePerfApi.AllCoresMask(), protect);
    }

    /// <summary>Alvos presos na última rodada: o Modo Jogo grava os PIDs uma vez só, no fim do tick.</summary>
    public int LastAppliedCount { get; private set; }

    /// <summary>Filtra pelo nome na lista do kernel: só os alvos ainda não presos chegam a ser abertos.</summary>
    internal int Apply(List<Infrastructure.ProcessSnapshot> snapshot, int gamePid, ulong mask, ulong all, Func<Process, bool>? protect)
    {
        LastAppliedCount = 0;
        if (snapshot.Count == 0) return 0;
        if (_skip.Count > 0) // PID que sumiu pode voltar como outro programa
        {
            _alivePids.Clear();
            for (int i = 0; i < snapshot.Count; i++) _alivePids.Add(snapshot[i].Pid);
            _skip.IntersectWith(_alivePids);
        }
        int n = 0;
        foreach (var snap in snapshot)
        {
            if (snap.Pid == gamePid || _applied.ContainsKey(snap.Pid) || _skip.Contains(snap.Pid) || !Targets.Contains(snap.Name)
                || CompetitiveProfiles.IsVanguardProtected(snap.Name)) continue;
            Process? p = null;
            try
            {
                if (!Infrastructure.ProcessUtil.CanOpen(snap.Pid, Infrastructure.ProcessUtil.QueryInformation | Infrastructure.ProcessUtil.SetInformation)) { _skip.Add(snap.Pid); continue; }
                p = Open(snap.Pid);
                if (protect?.Invoke(p) == true) { _skip.Add(snap.Pid); continue; }
                var aff = p.ProcessorAffinity;
                var prio = p.PriorityClass;
                // Afinidade escolhida pelo usuário (ou outro programa) e prioridades fora do normal ficam como estão.
                if ((ulong)(long)aff != all || prio is not (ProcessPriorityClass.Normal or ProcessPriorityClass.BelowNormal)) { _skip.Add(snap.Pid); continue; }
                // CPU Sets: fica fora do jogo, mas o Windows ainda pode usar outros núcleos se esses saturarem.
                // Recusado: fica como está. Afinidade rígida prenderia o programa num conjunto que pode não bastar.
                if (!CpuTopology.SetPreferredCoresById(snap.Pid, mask)) { _skip.Add(snap.Pid); continue; }
                bool changed = prio == ProcessPriorityClass.Normal;
                if (changed) p.PriorityClass = ProcessPriorityClass.BelowNormal;
                _applied[snap.Pid] = new AdjustedProcess(snap.Pid, p.ProcessName, aff, changed);
                int pid = snap.Pid;
                _s.Mutate(() => _s.BgCorePids.Add(pid));
                n++;
                LastAppliedCount++;
            }
            catch { _skip.Add(snap.Pid); }
            finally { p?.Dispose(); }
        }
        return n;
    }

    /// <summary>Devolve a afinidade e a prioridade de antes. Retorna quantos eram.</summary>
    public int RestoreAll()
    {
        int n = _applied.Count;
        foreach (var adjusted in _applied.Values)
        {
            try
            {
                using var p = Open(adjusted.Pid); // sumiu: ArgumentException, nada a restaurar
                if (!p.ProcessName.Equals(adjusted.Name, StringComparison.OrdinalIgnoreCase)) continue; // PID reaproveitado por outro programa
                CpuTopology.ClearPreferredCoresById(adjusted.Pid);
                if (adjusted.PriorityChanged && p.PriorityClass == ProcessPriorityClass.BelowNormal) p.PriorityClass = ProcessPriorityClass.Normal;
            }
            catch (Exception ex) { Infrastructure.AppLog.Debug("modo jogo", ex); }
        }
        _applied.Clear(); _skip.Clear(); _lastSample = default;
        Recover(_s); // o que ficou de uma sessão interrompida
        return n;
    }

    /// <summary>Depois de um fechamento no meio do jogo: quem ainda está preso nos 2 threads volta a ter todos e prioridade normal.</summary>
    private static void Recover(AppSettings s)
    {
        var pids = s.CopyList(x => x.BgCorePids);
        if (pids.Count == 0) return;
        ulong? mask = Infrastructure.NativePerfApi.LastTwoCoresMask();
        foreach (int pid in pids)
            try
            {
                using var p = Process.GetProcessById(pid);
                // O PID pode ter sido reaproveitado: só mexe se ainda é um alvo preso por CPU Sets ou exatamente nos 2 threads.
                if (!Targets.Contains(p.ProcessName)) continue;
                bool sets = CpuTopology.HasPreferredCores(pid);
                bool pinned = mask != null && (ulong)(long)p.ProcessorAffinity == mask;
                if (!sets && !pinned) continue;
                if (sets) CpuTopology.ClearPreferredCoresById(pid);
                if (pinned) p.ProcessorAffinity = (IntPtr)(long)Infrastructure.NativePerfApi.AllCoresMask();
                if (p.PriorityClass == ProcessPriorityClass.BelowNormal) p.PriorityClass = ProcessPriorityClass.Normal;
            }
            catch (Exception ex) { Infrastructure.AppLog.Debug("modo jogo", ex); }
        s.Mutate(s.BgCorePids.Clear);
        s.Save();
    }
}

/// <summary>
/// SetProcessInformation(ProcessPowerThrottling): ControlMask diz quais políticas o processo controla e StateMask liga cada uma.
/// EXECUTION_SPEED ligado = EcoQoS; controlado e desligado = HighQoS (nunca throttled); ControlMask 0 = o Windows decide.
/// </summary>
public static class PowerThrottling
{
    private const uint ExecutionSpeed = 0x1; // PROCESS_POWER_THROTTLING_EXECUTION_SPEED
    private const uint IgnoreTimerResolution = 0x4; // PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION

    public static bool SetEco(System.Diagnostics.Process p, bool eco) => Set(p, ExecutionSpeed, eco ? ExecutionSpeed : 0);
    public static bool Reset(System.Diagnostics.Process p) => Set(p, 0, 0);

    // Pelo PID, com handle mínimo e fechado na hora: é o caminho para o jogo e para os programas de fundo.
    public static bool SetEco(int pid, bool eco) => Set(pid, ExecutionSpeed, eco ? ExecutionSpeed : 0);
    /// <summary>No Windows 11, impede que o kernel ignore NtSetTimerResolution quando o app fica oculto/minimizado.</summary>
    public static bool SetIgnoreTimerResolution(int pid, bool ignore) => Set(pid, IgnoreTimerResolution, ignore ? IgnoreTimerResolution : 0);
    public static bool Reset(int pid) => Set(pid, 0, 0);

    private static bool Set(System.Diagnostics.Process p, uint control, uint state)
    {
        try { return Apply(p.Handle, control, state); }
        catch { return false; }
    }

    private static bool Set(int pid, uint control, uint state) =>
        Infrastructure.ProcessUtil.WithHandle(pid, Infrastructure.ProcessUtil.SetInformation, h => Apply(h, control, state));

    private static unsafe bool Apply(IntPtr handle, uint control, uint state)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(8)) return false;
        var st = new PROCESS_POWER_THROTTLING_STATE { Version = 1, ControlMask = control, StateMask = state };
        return PInvoke.SetProcessInformation(new HANDLE(handle), PROCESS_INFORMATION_CLASS.ProcessPowerThrottling, &st, (uint)sizeof(PROCESS_POWER_THROTTLING_STATE));
    }
}

/// <summary>
/// Notificações do Windows (a mesma chave do interruptor "Notificações" em Configurações → Sistema): desligadas enquanto o
/// jogo roda e devolvidas ao fechar. O valor de antes fica salvo nas configurações, então volta mesmo se o tHg fechar no meio.
/// </summary>
public static class Notifications
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\PushNotifications";
    private const string Name = "ToastEnabled";

    public static bool Mute(AppSettings s)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
            int cur = k.GetValue(Name) is int v ? v : 1;
            if (cur == 0) return false; // já estavam desligadas pelo usuário
            s.QuietRestore ??= cur;
            s.Save();
            k.SetValue(Name, 0, Microsoft.Win32.RegistryValueKind.DWord);
            Broadcast();
            return true;
        }
        catch { return false; }
    }

    public static void Restore(AppSettings s)
    {
        if (s.QuietRestore is not int prev) return;
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
            k.SetValue(Name, prev, Microsoft.Win32.RegistryValueKind.DWord);
            Broadcast();
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("modo jogo", ex); }
        s.QuietRestore = null;
        s.Save();
    }

    /// <summary>Avisa o Windows que a configuração mudou (WM_SETTINGCHANGE), sem esperar quem não responde.</summary>
    private static unsafe void Broadcast()
    {
        try
        {
            fixed (char* l = "Policy")
                PInvoke.SendMessageTimeout(new HWND(new IntPtr(0xFFFF)), 0x001A, default, new LPARAM((nint)l), SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG, 1000, out _);
        }
        catch (Exception ex) { Infrastructure.AppLog.Debug("modo jogo", ex); }
    }
}

/// <summary>
/// Pausa (como o Process Lasso / Process Explorer) programas pesados durante o jogo: ficam congelados, sem usar CPU,
/// e voltam exatamente de onde pararam quando o jogo fecha. Nunca pausa o próprio jogo, processos do sistema,
/// anti-cheats, Discord, OBS ou o tHg. Os PIDs pausados ficam salvos, e o tHg retoma na próxima abertura se fechar no meio.
/// </summary>
public static class ProcessPause
{
    private static readonly FrozenSet<string> Never = new[]
    {
        "System", "csrss", "winlogon", "wininit", "services", "lsass", "svchost", "dwm", "explorer", "audiodg", "MsMpEng",
        "tHgOptimization", "vgc", "vgtray", "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService", "FACEIT", "faceitservice",
        "Discord", "obs64", "obs32", "steam", "steamwebhelper", "RiotClientServices", "VALORANT", "VALORANT-Win64-Shipping", "vgm",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static int Pause(AppSettings s, int gamePid)
    {
        var names = s.GameModeSuspendList.Split(',', ';').Select(n => n.Trim().Replace(".exe", "", StringComparison.OrdinalIgnoreCase))
                     .Where(n => n.Length > 0 && !Never.Contains(n) && !Core.Software.ProcessPolicyDb.IsNeverSuspend(n))
                     .ToHashSet(StringComparer.OrdinalIgnoreCase);
        int n = 0;
        const uint ProcessSuspendResume = 0x0800;
        foreach (var snap in Infrastructure.ProcessUtil.Snapshot())
        {
            if (snap.Pid == gamePid || snap.Pid == Environment.ProcessId || !names.Contains(snap.Name)) continue;
            if (Infrastructure.ProcessUtil.WithHandle(snap.Pid, ProcessSuspendResume, h => NtSuspendProcess(h) == 0))
            {
                s.Mutate(() => { s.SuspendedPids.Add(snap.Pid); s.SuspendedPidNames[snap.Pid] = snap.Name; });
                n++;
            }
        }
        if (n > 0) s.Save();
        return n;
    }

    public static void ResumeAll(AppSettings s)
    {
        var entries = s.Read(x => x.SuspendedPids.Select(pid =>
            (Pid: pid, Name: x.SuspendedPidNames != null && x.SuspendedPidNames.TryGetValue(pid, out var nm) ? nm : null)).ToList());
        if (entries.Count == 0) return;
        const uint ProcessSuspendResume = 0x0800;
        foreach (var (pid, expectedName) in entries)
        {
            try
            {
                if (expectedName != null)
                {
                    string? actual = Infrastructure.ProcessUtil.NameOf(pid);
                    if (actual == null || !string.Equals(actual, expectedName, StringComparison.OrdinalIgnoreCase)) continue;
                }
                Infrastructure.ProcessUtil.WithHandle(pid, ProcessSuspendResume, h => NtResumeProcess(h) == 0);
            }
            catch (Exception ex) { Infrastructure.AppLog.Warn("modo jogo", ex); }
        }
        s.Mutate(() => { s.SuspendedPids.Clear(); s.SuspendedPidNames.Clear(); });
        s.Save();
    }

    [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr process);
}

/// <summary>
/// Prioridade de disco (I/O) e de memória por processo (NtSetInformationProcess): o que o Process Lasso chama de
/// "I/O priority" e "memory priority". Disco: 0 muito baixa, 1 baixa, 2 normal, 3 alta. Memória: 1 a 5 (5 = normal, o máximo).
/// </summary>
public static class ProcessIo
{
    public static bool SetIoPriority(Process p, int level)
    {
        try { int v = Math.Clamp(level, 0, 3); return NtSetInformationProcess(p.Handle, 33 /* ProcessIoPriority */, ref v, 4) == 0; }
        catch { return false; }
    }

    public static bool SetPagePriority(Process p, int level)
    {
        try { int v = Math.Clamp(level, 1, 5); return NtSetInformationProcess(p.Handle, 39 /* ProcessPagePriority */, ref v, 4) == 0; }
        catch { return false; }
    }

    public static bool SetPagePriority(int pid, int level)
    {
        int clamped = Math.Clamp(level, 1, 5);
        return Infrastructure.ProcessUtil.WithHandle(pid, Infrastructure.ProcessUtil.SetInformation, h =>
        {
            int v = clamped;
            return NtSetInformationProcess(h, 39 /* ProcessPagePriority */, ref v, 4) == 0;
        });
    }

    /// <summary>
    /// Pelo PID, com handle mínimo: é o caminho para o jogo. O nível alto (3) exige SeIncreaseBasePriorityPrivilege, que
    /// o administrador tem mas vem desligado; sem ele o Windows responde STATUS_PRIVILEGE_NOT_HELD e o retorno é false.
    /// </summary>
    public static bool SetIoPriority(int pid, int level)
    {
        int clamped = Math.Clamp(level, 0, 3);
        if (clamped == 3) EnableHighIoPrivilege();
        return Infrastructure.ProcessUtil.WithHandle(pid, Infrastructure.ProcessUtil.SetInformation, h =>
        {
            int v = clamped;
            return NtSetInformationProcess(h, 33 /* ProcessIoPriority */, ref v, 4) == 0;
        });
    }

    /// <summary>Prioridade de disco atual, ou null se o Windows negar.</summary>
    internal static int? GetIoPriority(int pid)
    {
        int level = -1;
        bool ok = Infrastructure.ProcessUtil.WithHandle(pid, Infrastructure.ProcessUtil.QueryLimited, h =>
            NtQueryInformationProcess(h, 33 /* ProcessIoPriority */, ref level, 4, out _) == 0);
        return ok ? level : null;
    }

    private static bool _privilegeTried;

    private static void EnableHighIoPrivilege()
    {
        if (_privilegeTried) return;
        _privilegeTried = true;
        try { Infrastructure.NativePerfApi.EnablePrivilege("SeIncreaseBasePriorityPrivilege"); } catch (Exception ex) { Infrastructure.AppLog.Debug("modo jogo", ex); }
    }

    [DllImport("ntdll.dll")] private static extern int NtSetInformationProcess(IntPtr process, int infoClass, ref int info, int length);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, ref int info, int length, out int returned);
}

/// <summary>SysMain (Superfetch) e Windows Search parados durante o jogo e religados ao fechar; a lista fica salva.</summary>
public static class GameServices
{
    private static readonly string[] Names = { "SysMain", "WSearch" };

    public static int Stop(AppSettings s)
    {
        int n = 0;
        foreach (var name in Names)
        {
            if (Infrastructure.ServiceStatus.IsRunning(name) is bool running)
            {
                if (!running) continue;
            }
            else
            {
                var (code, output) = SecurityAudit.Run("sc.exe", $"query {name}", 10_000);
                if (code != 0 || !output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase) && !output.Contains(" 4 ", StringComparison.Ordinal)) continue;
            }
            if (Infrastructure.ServiceStatus.StopService(name) || SecurityAudit.Run("sc.exe", $"stop {name}", 20_000).Code == 0)
            {
                s.Mutate(() => s.StoppedServices.Add(name));
                n++;
            }
        }
        if (n > 0) s.Save();
        return n;
    }

    public static void Restart(AppSettings s)
    {
        var stopped = s.CopyList(x => x.StoppedServices);
        if (stopped.Count == 0) return;
        foreach (var name in stopped.Where(n => Names.Contains(n)))
        {
            if (!Infrastructure.ServiceStatus.StartService(name))
                SecurityAudit.Run("sc.exe", $"start {name}", 20_000);
        }
        s.Mutate(s.StoppedServices.Clear);
        s.Save();
    }
}
