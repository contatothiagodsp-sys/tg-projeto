using System;
using System.Collections.Generic;
using ThgOptimization;

namespace ThgOptimization.Tests;

public class GameModeLifecycleTests
{
    [Fact]
    public void A016_SetLibrary_invalida_cache_negativo_e_reconhece_mesmo_pid_sem_troca_de_foco()
    {
        var settings = new AppSettings { AutoGameMode = true };
        var time = new TestTimeProvider();
        using var frames = new FrameMonitor();
        var detected = new List<(int Pid, string Process, string Name)>();

        var probe = new GameModeEngine.ForegroundProbe
        {
            GetForegroundPid = () => 4242,
            GetProcessName = pid => pid == 4242 ? "meujogo_unico" : null,
            GetImagePath = pid => pid == 4242 ? @"C:\Jogos\MeuJogo\meujogo_unico.exe" : null,
            OnGameDetected = (pid, proc, name) => detected.Add((pid, proc, name)),
        };

        using var engine = new GameModeEngine(settings, null, probe, time);

        // Tick 1: biblioteca ainda vazia -> não é reconhecido como jogo.
        engine.Tick(frames);
        Assert.Empty(detected);

        // Biblioteca chega depois; foco não muda (mesmo PID 4242).
        engine.SetLibrary(new List<LibGame>
        {
            new()
            {
                Store = "Custom",
                Id = "meujogo",
                Name = "Meu Jogo Único",
                InstallDir = @"C:\Jogos\MeuJogo",
                ExePath = @"C:\Jogos\MeuJogo\meujogo_unico.exe",
            }
        });

        // Tick 2: deve reconhecer imediatamente no mesmo PID.
        engine.Tick(frames);
        var match = Assert.Single(detected);
        Assert.Equal(4242, match.Pid);
        Assert.Equal("Meu Jogo Único", match.Name);
    }

    [Fact]
    public void A016_Falha_transitoria_de_nome_nao_entra_no_cache_negativo()
    {
        var settings = new AppSettings { AutoGameMode = true };
        var time = new TestTimeProvider();
        using var frames = new FrameMonitor();
        var detected = new List<(int Pid, string Process, string Name)>();
        int nameAttempts = 0;

        var probe = new GameModeEngine.ForegroundProbe
        {
            GetForegroundPid = () => 5150,
            GetProcessName = _ => (++nameAttempts == 1 ? null : "meujogo_trans"),
            GetImagePath = pid => pid == 5150 ? @"C:\Jogos\Trans\meujogo_trans.exe" : null,
            OnGameDetected = (pid, proc, name) => detected.Add((pid, proc, name)),
        };

        using var engine = new GameModeEngine(settings, null, probe, time);
        engine.SetLibrary(new List<LibGame>
        {
            new()
            {
                Store = "Custom",
                Id = "trans",
                Name = "Jogo Transitório",
                InstallDir = @"C:\Jogos\Trans",
                ExePath = @"C:\Jogos\Trans\meujogo_trans.exe",
            }
        });

        // Tick 1: leitura do nome falha de forma transitória (null).
        engine.Tick(frames);
        Assert.Empty(detected);

        // Tick 2: nome volta no mesmo PID, sem SetLibrary nem troca de foco.
        engine.Tick(frames);
        var match = Assert.Single(detected);
        Assert.Equal(5150, match.Pid);
        Assert.Equal("Jogo Transitório", match.Name);
    }

    [Fact]
    public void A016_Cache_negativo_expira_apos_ttl()
    {
        var settings = new AppSettings { AutoGameMode = true };
        var time = new TestTimeProvider();
        using var frames = new FrameMonitor();
        int imageCalls = 0;

        var probe = new GameModeEngine.ForegroundProbe
        {
            GetForegroundPid = () => 6060,
            GetProcessName = _ => "bloco_notas",
            GetImagePath = _ => { imageCalls++; return @"C:\Windows\notepad.exe"; },
        };

        using var engine = new GameModeEngine(settings, null, probe, time);

        engine.Tick(frames);
        engine.Tick(frames);
        Assert.Equal(1, imageCalls);

        // Avança além do TTL do cache negativo: a próxima tentativa reavalia o PID.
        time.Advance(TimeSpan.FromSeconds(20));
        engine.Tick(frames);
        Assert.Equal(2, imageCalls);
    }

    [Fact]
    public void A057_Dispose_idempotente_nao_executa_sequencia_de_encerramento_duas_vezes()
    {
        var settings = new AppSettings();
        settings.GameModePrevRefresh[@"\\.\DISPLAY1"] = 60;
        int restoreCalls = 0;
        var backend = new FakeShutdownDisplayBackend(() => restoreCalls++);

        // Nota: ctor sem GameModePrevRefresh pendente? Não, aqui já tem, então construímos sem pendência e adicionamos depois para testar Dispose direto.
        settings.GameModePrevRefresh.Clear();
        var engine = new GameModeEngine(settings, backend);
        settings.GameModePrevRefresh[@"\\.\DISPLAY1"] = 60;

        engine.Dispose();
        engine.Dispose();

        Assert.Equal(1, restoreCalls);
    }

    [Fact]
    public async System.Threading.Tasks.Task A057_Fim_normal_falha_por_etapa_e_dispose_concorrente_liberam_uma_vez_em_ordem_unica()
    {
        var log = new List<string>();
        void Step(string name) { lock (log) log.Add(name); }

        var hooks = new GameModeEngine.ShutdownHooks
        {
            ReleaseTimer = () => Step("timer"),
            StopWhea = () => Step("whea"),
            RestoreWlan = () => { Step("wlan"); throw new InvalidOperationException("falha recuperável simulada"); },
            RestoreEpp = () => Step("epp"),
            RestoreClients = () => Step("clients"),
            ReadBalancerOffenders = () => { Step("offenders"); return new List<(string, int)>(); },
            DisposeNet = () => Step("net"),
            DisposeIoProbe = () => Step("ioProbe"),
            RestoreBalancer = () => { Step("balancer"); return 0; },
            RestoreEco = () => Step("eco"),
            RestoreCores = () => Step("cores"),
            ResetSelfProcess = () => Step("self"),
            RestoreGame = () => Step("game"),
            RestoreNotifications = () => Step("notifications"),
            ResumePausedProcesses = () => Step("pause"),
            RestartStoppedServices = () => Step("services"),
            RestoreDisplayRefresh = () => { Step("display"); return Array.Empty<string>(); },
        };

        // 1. Fim normal com falha no meio continua até o fim e não reexecuta no Dispose.
        var settings1 = new AppSettings();
        using var engine1 = new GameModeEngine(settings1, null, null, null, hooks);
        string? notifyTitle = null;
        engine1.Notify += (t, _) => notifyTitle = t;
        engine1.MarkSessionOpenForTest();
        engine1.EndForTest();
        engine1.Dispose();

        Assert.NotNull(notifyTitle);
        Assert.Equal(new[]
        {
            "timer", "whea", "wlan", "epp", "clients",
            "offenders", "net", "ioProbe", "balancer", "eco", "cores",
            "self", "game", "notifications", "pause", "services", "display"
        }, log);

        // 2. Dispose concorrente com sessão aberta libera cada recurso uma única vez, na mesma ordem comum.
        log.Clear();
        var settings2 = new AppSettings();
        var engine2 = new GameModeEngine(settings2, null, null, null, hooks);
        string? notify2 = null;
        engine2.Notify += (t, _) => notify2 = t;
        engine2.MarkSessionOpenForTest();

        using var gate = new System.Threading.ManualResetEventSlim(false);
        var tasks = new System.Threading.Tasks.Task[6];
        for (int i = 0; i < tasks.Length; i++)
        {
            tasks[i] = System.Threading.Tasks.Task.Run(() =>
            {
                gate.Wait();
                engine2.Dispose();
            });
        }
        gate.Set();
        await System.Threading.Tasks.Task.WhenAll(tasks);

        Assert.Null(notify2);
        Assert.Equal(new[]
        {
            "timer", "whea", "wlan", "epp", "clients",
            "net", "ioProbe", "balancer", "eco", "cores",
            "self", "game", "notifications", "pause", "services", "display"
        }, log);
    }

    private sealed class FakeShutdownDisplayBackend : DisplayTuner.IDisplayBackend
    {
        private readonly Action _onSet;
        public FakeShutdownDisplayBackend(Action onSet) => _onSet = onSet;
        public List<DisplayState> List() => new();
        public int? ReadCurrentHz(string device) => 144;
        public int? ReadRegistryHz(string device) => 60;
        public (bool Ok, string Message) SetRefresh(string device, int hz, bool persistRegistry)
        {
            _onSet();
            return (false, "falha simulada");
        }
    }
}
