using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ThgOptimization;

/// <summary>Constantes de modo de tema compartilhadas entre núcleo e UI.</summary>
public static class ThemeModes
{
    public const string System = "system", Dark = "dark", Obsidian = "obsidian", Light = "light";
}

public sealed record BenchRun(DateTime Date, double? Multi, double? Single, bool Sustained, string Cpu);

/// <summary>Resultado dos benchmarks de jogo (Test = "gpu", "sim" ou "mem"). Score é usado para a barra do histórico.</summary>
public sealed record BenchRecord(DateTime Date, string Test, double Score, string Summary);

/// <summary>Programa extra que abre antes do jogo (ex.: ferramenta de comando/monitoramento) e pode fechar junto com ele.</summary>
public sealed class HelperProgram
{
    public string Path { get; set; } = "";
    public string Args { get; set; } = "";
    public bool CloseWithGame { get; set; } = true;
    public string Display => System.IO.Path.GetFileName(Path) + (string.IsNullOrWhiteSpace(Args) ? "" : " " + Args);
}

/// <summary>Perfil de um jogo na aba GAME: desempenho, argumentos de gráficos e programas auxiliares.</summary>
public sealed class GameProfile
{
    public string Priority { get; set; } = "normal";   // normal | above | high
    public bool HighPerfPlan { get; set; }
    public bool GpuHigh { get; set; }
    public bool DisableFso { get; set; }
    public string? ExePath { get; set; }
    public string WinMode { get; set; } = "default";   // default | full | borderless | window
    public string Res { get; set; } = "default";       // default | 1280x720 | 1920x1080 | 2560x1440 | 3840x2160
    public int Hz { get; set; }                        // 0 = não definir
    public string Style { get; set; } = "source";      // source | unity | unreal
    public string Extra { get; set; } = "";
    public List<HelperProgram> Helpers { get; set; } = new();
    /// <summary>Timer de 0,5 ms neste jogo: "default" ou "off" (a medição não viu ganho). Ver Core.Performance.TimerMeasurement.</summary>
    public string TimerResolution { get; set; } = "default";
    /// <summary>A medição do timer já foi oferecida para este jogo: pergunta uma vez só.</summary>
    public bool TimerMeasureOffered { get; set; }
    /// <summary>Itens do overlay neste jogo. Null = usa a escolha global (lista vazia é uma escolha: não mostrar nada).</summary>
    public List<string>? OverlayItems { get; set; }
    /// <summary>Canto do overlay neste jogo. Null = usa o global.</summary>
    public string? OverlayCorner { get; set; }

    internal GameProfile Copy()
    {
        var c = (GameProfile)MemberwiseClone();
        c.Helpers = new List<HelperProgram>(Helpers ?? new());
        c.OverlayItems = OverlayItems == null ? null : new List<string>(OverlayItems);
        return c;
    }
}

/// <summary>Perfil de overclock: limite de energia (W) e teto de clock (MHz, null = sem teto).</summary>
public sealed record OcProfile(double PowerW, uint? CapMhz);

/// <summary>Jogo adicionado à mão (qualquer .exe).</summary>
public sealed class CustomGame
{
    public string Name { get; set; } = "";
    public string Exe { get; set; } = "";
    public string Args { get; set; } = "";
}

/// <summary>Registro de uma pasta anterior movida para quarentena (.nao-confiavel-*) e do que foi descartado na importação.</summary>
public sealed record QuarantineNotice(string QuarantineFolder, List<string> Discarded);

/// <summary>Configurações em %AppData%\tHgOptimization. A chave da API é cifrada com DPAPI (só este usuário do Windows a lê).</summary>
public sealed class AppSettings
{
    /// <summary>
    /// %ProgramData%\tHgOptimization\users\&lt;SID&gt;, que só administradores alteram (ver SecureFolder). Antes ficava em
    /// %AppData%, onde qualquer programa do usuário escreve, e o tHg (administrador) lê dali o que executar e restaurar.
    /// </summary>
    public static string Folder => _folder ??= SecureFolder.User;
    private static string? _folder; // preguiçoso: criar a pasta e travar o ACL só quando alguém precisar dela

    /// <summary>Testes de UI: configurações numa pasta temporária, nunca na do usuário que roda os testes.</summary>
    internal static void UseFolderForTests(string folder) => _folder = folder;
    /// <summary>Pasta injetada para testes (null quando não isolado); permite conferir sem materializar <see cref="Folder"/>.</summary>
    internal static string? TestFolderOverride => _folder;
    /// <summary>Pasta das versões antigas (o settings.json dela é migrado, sem o que for executável, na primeira abertura).</summary>
    private static string LegacyFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "tHgOptimization");
    private static string FilePath => Path.Combine(Folder, "settings.json");
    private static string BackupsPath => Path.Combine(Folder, "backups.json");
    private static string SessionsPath => Path.Combine(Folder, "sessions.json");
    private const string VaultStrictMarker = ".vault-migrated";

    /// <summary>Versão do formato deste arquivo. Ausente (0) = veio de antes da 1.6: ver Infrastructure.SettingsMigration.</summary>
    public int SettingsVersion { get; set; }
    /// <summary>Última versão (Major.Minor) cujas novidades o usuário viu.</summary>
    public string? LastSeenVersion { get; set; }

    // BENCH: últimos resultados (mais recente primeiro)
    public List<BenchRun> BenchRuns { get; set; } = new();
    public List<BenchRecord> BenchRecords { get; set; } = new();

    // OTIMIZA: valores originais dos ajustes do Windows antes da primeira alteração ("<ausente>" = não existia)
    public SettingsMap TweakBackup { get; set; } = new();
    /// <summary>ComDB original (reservas de números COM) antes da primeira "liberação".</summary>
    public byte[]? ComDbBackup { get; set; }
    /// <summary>Programas de inicialização removidos, para "Restaurar removidos".</summary>
    public List<StartupBackup> StartupRemoved { get; set; } = new();
    /// <summary>Estado anterior das aprovações de inicialização alteradas pelo tHg, para "Desfazer tudo".</summary>
    public List<StartupApprovedBackup> StartupApproved { get; set; } = new();

    /// <summary>INTEGRAÇÃO: ordem dos canais de cada dispositivo de luz (chave = LightDevice.Key), ex.: "GRB" em fans ARGB.</summary>
    public Dictionary<string, string> LightColorOrder { get; set; } = new();
    /// <summary>Sem escolha manual, usa as regras por fabricante (ColorOrderAuto.Regras). Desligado: só o contrato da ponte e a escolha manual.</summary>
    public bool LightAutoOrder { get; set; } = true;
    /// <summary>Perfil do overlay: economy, balanced ou detailed. Ausente nas versões antigas = balanced, o ritmo que já era usado.</summary>
    public string MonitorProfile { get; set; } = "balanced";
    /// <summary>Teto de atualizações por segundo dos efeitos de luz. Nunca passa de 30, mesmo com outro valor aqui.</summary>
    public int LightMaxFps { get; set; } = 30;
    /// <summary>INTEGRAÇÃO: troca o perfil do teclado AULA HE pelo jogo aberto (Valorant/CS2 → FPS, LoL → LoL).</summary>
    public bool AulaAutoProfile { get; set; } = true;
    /// <summary>Perfis do teclado (0–3 = perfis 1 a 4 do driver da AULA) usados na troca automática.</summary>
    public int AulaProfileFps { get; set; }
    public int AulaProfileLol { get; set; } = 1;

    // GAME
    public Dictionary<string, GameProfile> GameProfiles { get; set; } = new();
    public List<CustomGame> CustomGames { get; set; } = new();

    // Modo Jogo automático (GAME · Modo Jogo)
    public bool AutoGameMode { get; set; }
    /// <summary>
    /// GAME BOOST (2.4): ids dos ajustes do Windows que o Boost ligou nesta sessão. Gravado antes de mexer em cada um, para
    /// desfazer ao desligar, ao fechar o app e, se o app caiu, na próxima abertura.
    /// </summary>
    public List<string> BoostSessionTweaks { get; set; } = new();
    /// <summary>Jogos que o GAME BOOST marcou para a GPU dedicada (PC com duas GPUs). Desmarcados quando o Boost desliga.</summary>
    public List<string> BoostGpuPrefExes { get; set; } = new();
    /// <summary>Manter o GAME BOOST ligado ao fechar e reabrir o app. Desligado: fechar o tHg devolve o Windows ao que era.</summary>
    public bool BoostKeepAfterExit { get; set; }
    /// <summary>Modo leve durante o jogo: pausa painel, efeitos e sensores que não aparecem no overlay e libera a janela.</summary>
    public bool BoostLightAgent { get; set; } = true;
    public bool GameModeCleanRam { get; set; } = true;
    public bool GameModePowerPlan { get; set; } = true;
    public bool GameModeAffinity { get; set; }
    public bool GameModeCloseApps { get; set; }
    /// <summary>Timer do Windows em 0,5 ms enquanto o jogo roda (opt-in pelo ajuste competitivo).</summary>
    public bool GameModeTimer { get; set; }
    /// <summary>Notificações do Windows silenciadas durante o jogo.</summary>
    public bool GameModeQuiet { get; set; } = true;
    /// <summary>Monitor na taxa máxima quando o jogo abre.</summary>
    public bool GameModeMaxRefresh { get; set; } = true;
    /// <summary>Pausar programas pesados (nomes separados por vírgula) enquanto o jogo roda.</summary>
    public bool GameModeSuspend { get; set; }
    public string GameModeSuspendList { get; set; } = "Overwolf, AdobeARM, CCXProcess";
    /// <summary>Processos pausados agora (para retomar mesmo se o tHg fechar no meio).</summary>
    public List<int> SuspendedPids { get; set; } = new();
    /// <summary>Nome do processo por PID pausado para evitar retomar PID reciclado pelo Windows.</summary>
    public Dictionary<int, string> SuspendedPidNames { get; set; } = new();
    /// <summary>EcoQoS (modo de eficiência) em navegadores, launchers e Discord enquanto o jogo roda.</summary>
    public bool GameModeEcoQos { get; set; } = true;
    /// <summary>Discord, navegadores, Spotify e launchers separados do jogo por CPU Sets (prioridade abaixo do normal), conforme o plano de CPU. Padrão: ver <see cref="ManyThreads"/>.</summary>
    public bool GameModeBgCores { get; set; } = ManyThreads;
    /// <summary>PIDs presos nos threads de fundo agora (para devolver todos os núcleos mesmo se o tHg fechar no meio).</summary>
    public List<int> BgCorePids { get; set; } = new();
    /// <summary>Clientes do LoL/Riot rebaixados pelos perfis automáticos (para devolver tudo mesmo se o tHg fechar no meio).</summary>
    public List<int> ClientDemotedPids { get; set; } = new();
    /// <summary>
    /// Tira o primeiro núcleo físico (interrupções e DPCs do Windows) dos núcleos preferidos do jogo. Só por escolha do usuário:
    /// a contagem de threads não diz se o corte ajuda, e num CCD único ele só tira capacidade do escalonador. Ver SettingsMigration.
    /// </summary>
    public bool GameModeAvoidCpu0 { get; set; }
    /// <summary>
    /// Ligado de fábrica com 12 threads ou mais (6C/12T em diante). Quem já tem o arquivo de configurações continua com o que está nele.
    /// </summary>
    private static bool ManyThreads => Environment.ProcessorCount >= 12;
    /// <summary>Pausar SysMain e Windows Search enquanto o jogo roda.</summary>
    public bool GameModeServices { get; set; }
    /// <summary>Serviços parados pelo Modo Jogo (para religar mesmo se o tHg fechar no meio).</summary>
    public List<string> StoppedServices { get; set; } = new();
    /// <summary>Valor das notificações antes do Modo Jogo silenciar (para voltar mesmo se o app fechar no meio).</summary>
    public int? QuietRestore { get; set; }
    /// <summary>Plano e modo de energia de antes do Modo Jogo: voltam na próxima abertura se o tHg fechar no meio do jogo.</summary>
    public string? GameModePrevScheme { get; set; }
    public string? GameModePrevOverlay { get; set; }
    /// <summary>Taxa de atualização (Hz) anterior por monitor alterada temporariamente na sessão do Modo Jogo.</summary>
    public Dictionary<string, int> GameModePrevRefresh { get; set; } = new();
    /// <summary>Rebaixa programas de fundo que monopolizam a CPU durante o jogo (como o ProBalance do Process Lasso).</summary>
    public bool GameModeProBalance { get; set; } = true;
    /// <summary>Coloca o overlay em perfil econômico automaticamente durante o jogo para reduzir disputa pela CPU.</summary>
    public bool GameModeAutoEconomyOverlay { get; set; }
    /// <summary>Forçar o DLSS mais novo nos perfis NVIDIA (placas RTX).</summary>
    public bool NvDlssLatest { get; set; } = true;
    /// <summary>Gravações de frametime feitas pelo usuário (resumo; o CSV fica em Documentos).</summary>
    public List<CaptureResult> Captures { get; set; } = new();
    /// <summary>Teste de ajuste do Performance Lab em andamento. Precisa sobreviver ao reinício que alguns ajustes exigem.</summary>
    public Core.Benchmark.LabTweakRun? BenchLabTweakRun { get; set; }
    /// <summary>Capturas do Performance Lab (máximo 200). O frame a frame fica no CSV, em Documentos.</summary>
    public List<Core.Benchmark.BenchmarkSession> BenchLabSessions { get; set; } = new();
    /// <summary>Comparações do Performance Lab (máximo 50), uma por teste.</summary>
    public List<Core.Benchmark.AbComparison> AbComparisons { get; set; } = new();
    /// <summary>Medições do Validador Rápido (Antes × Depois) na página Bench.</summary>
    public Core.Benchmark.QuickValidationSnapshot? QuickValidationBefore { get; set; }
    public Core.Benchmark.QuickValidationSnapshot? QuickValidationAfter { get; set; }
    /// <summary>Medição de referência da verificação pós-driver e a versão do driver de vídeo em que ela foi feita.</summary>
    public Core.Benchmark.QuickValidationSnapshot? DriverBaselineSnapshot { get; set; }
    public string? DriverBaseline { get; set; }
    /// <summary>Teste aberto no Lab: fechar o app no meio não perde as capturas já feitas.</summary>
    public string? BenchLabExperimentId { get; set; }
    /// <summary>Modificadores do atalho de captura do Lab (MOD_*). 0 = padrão Ctrl+Shift; 0x8000 = nenhum.</summary>
    public uint BenchLabHotkeyMods { get; set; }
    /// <summary>Tecla do atalho de captura do Lab (código virtual). 0 = padrão F10.</summary>
    public uint BenchLabHotkeyVk { get; set; }
    /// <summary>Apps pré-instalados removidos pela Limpeza do Windows (para "Reinstalar removidos").</summary>
    public List<string> RemovedApps { get; set; } = new();
    /// <summary>Último teste de engasgos (latência de drivers).</summary>
    public LatencyResult? LastLatency { get; set; }
    /// <summary>Monitor com G-SYNC / FreeSync ligado: muda a receita dos perfis do driver.</summary>
    public bool HasVrr { get; set; }
    /// <summary>Quando o TURBO foi aplicado pela primeira vez: divide as sessões em "antes" e "depois".</summary>
    public DateTime? TurboAppliedAt { get; set; }
    public List<GameSessionRecord> GameSessions { get; set; } = new();

    // ---- tHg Intelligence (2.0). Só campos novos com padrão: um settings.json de versões anteriores abre sem migração. ----
    /// <summary>Quanto o motor pode fazer sozinho: "diagnosis" (só diagnostica), "recommend" (padrão) ou "safe-auto". Ver Core.Intelligence.AutomationLevel.</summary>
    public string IntelligenceAutomation { get; set; } = "recommend";
    /// <summary>Ações de classe B que o usuário pré-aprovou para o nível "safe-auto".</summary>
    public List<string> IntelligenceAutoActions { get; set; } = new();
    /// <summary>A apresentação do tHg Intelligence já foi mostrada (ou pulada).</summary>
    public bool IntelligenceOnboardingDone { get; set; }
    /// <summary>Sonda de rede durante o jogo (um ping a cada 5 s para o roteador).</summary>
    public bool IntelligenceNetProbe { get; set; } = true;
    /// <summary>Dias que o histórico do tHg Intelligence fica guardado.</summary>
    public int IntelligenceRetentionDays { get; set; } = 180;
    /// <summary>Medição do timer em andamento: uma sessão sem o timer de 0,5 ms no jogo escolhido.</summary>
    public Core.Performance.PendingMeasurement? PendingTimerMeasurement { get; set; }
    /// <summary>Medição de um ajuste do Windows que atravessa um reinício (Integridade de Memória, agendamento de GPU).</summary>
    public Core.Performance.PendingMeasurement? PendingMeasurement { get; set; }
    /// <summary>Versão do driver de vídeo na última abertura: se mudar, sugere limpar o cache de shaders.</summary>
    public string? LastGpuDriver { get; set; }

    /// <summary>Limpeza do DDU agendada para o Modo de Segurança ("Fabricante|backup|wu|shaders|restos").</summary>
    public string? DduPending { get; set; }

    /// <summary>Instalador de driver baixado e ainda não instalado (ou instalado e ainda não apagado).</summary>
    public PendingDriver? PendingDriver { get; set; }

    // Bandeja do sistema e atalho do overlay
    public bool CloseToTray { get; set; } = true;
    public bool TrayHintShown { get; set; }
    /// <summary>Modificadores do atalho do overlay (MOD_*). 0 = padrão Ctrl+Shift; 0x8000 = nenhum.</summary>
    public uint OverlayHotkeyMods { get; set; }
    /// <summary>Tecla do atalho do overlay (código virtual). 0 = padrão O.</summary>
    public uint OverlayHotkeyVk { get; set; }
    /// <summary>Atalhos globais da 3.2 (ver GlobalHotkeys): Mods 0 = padrão, 0x8000 = nenhum; Vk 0 = padrão, 0xFFFF = desligado.</summary>
    public uint BoostHotkeyMods { get; set; }
    public uint BoostHotkeyVk { get; set; }
    public uint RamHotkeyMods { get; set; }
    public uint RamHotkeyVk { get; set; }
    public uint ShowHotkeyMods { get; set; }
    public uint ShowHotkeyVk { get; set; }

    /// <summary>O scan de hardware do primeiro uso já rodou (HardwareCaps tem o resultado).</summary>
    public bool FirstHardwareScanDone { get; set; }
    /// <summary>Mostrar telas LCD, RGB e afins mesmo sem o hardware detectado.</summary>
    public bool ShowAllHardwareModules { get; set; }
    /// <summary>Modo Avançado: exibe abas de baixo nível (Overclock, Stress, Engasgos, DDU, Competitivo, Maker).</summary>
    public bool AdvancedMode { get; set; }
    /// <summary>Assistente de boas-vindas inicial já concluído.</summary>
    public bool AppOnboardingDone { get; set; }
    /// <summary>Instalação nova: o assistente da primeira abertura ainda não apareceu. Quem atualiza não recebe (fica false).</summary>
    public bool FirstRunPending { get; set; }
    /// <summary>Perfil escolhido no onboarding: gamer | enthusiast | maker.</summary>
    public string UserProfile { get; set; } = "gamer";
    /// <summary>Último resultado da detecção de hardware (null = ainda não detectado: nada fica escondido).</summary>
    public Infrastructure.HardwareCaps? HardwareCaps { get; set; }

    /// <summary>Categorias do menu que o usuário deixou abertas.</summary>
    public List<string> OpenNavGroups { get; set; } = new();
    /// <summary>Ids (SensorRow.Id) dos sensores fixados no topo da página Sensores.</summary>
    public List<string> PinnedSensors { get; set; } = new();
    /// <summary>Última falha já avisada (para não repetir o aviso).</summary>
    public DateTime? LastCrashSeen { get; set; }
    /// <summary>Até que byte do falhas.txt o usuário já foi avisado (CrashReporter).</summary>
    public long CrashLogSeen { get; set; }

    // Atualizações
    public bool AutoCheckUpdates { get; set; } = true;
    /// <summary>Canal beta: recebe também a pre-release "beta" (versão de teste, publicada pelo branch beta).</summary>
    public bool BetaUpdates { get; set; }
    public DateTime? LastUpdateCheck { get; set; }
    /// <summary>Versão cujo instalador já foi executado; se o app reabrir ainda na anterior, não reinstala sozinho em ciclo.</summary>
    public string? UpdateTriedVersion { get; set; }
    /// <summary>O app estava só na bandeja quando a atualização começou: reabre do mesmo jeito.</summary>
    public bool ResumeInTray { get; set; }

    // Overclock (NVIDIA): 5 perfis e reaplicar ao abrir
    public List<OcProfile?> OcProfiles { get; set; } = new() { null, null, null, null, null };
    public int OcAutoProfile { get; set; } = -1;
    /// <summary>O usuário já leu o aviso de risco e garantia antes de ajustar a GPU.</summary>
    public bool OcRiskAccepted { get; set; }
    /// <summary>Teto de clock aplicado pelo tHg. Vale até reiniciar o PC: a NVML não informa o teto em vigor, então fica guardado com o horário.</summary>
    public uint? OcAppliedCapMhz { get; set; }
    public DateTime? OcAppliedCapAtUtc { get; set; }
    /// <summary>Placa para a qual o aviso foi aceito ("fabricante:modelo"). Outra placa pede o aceite de novo.</summary>
    public string? OcRiskHardwareId { get; set; }
    /// <summary>Beta do offset de clock da GPU: libera o OcGate só para NVIDIA e AMD. Ligado pelo usuário, com aviso.</summary>
    public bool OcGpuOffsetBeta { get; set; }

    /// <summary>Alertas com o app na bandeja: temperatura alta, disco e bateria piorando.</summary>
    public bool AlertsEnabled { get; set; } = true;
    /// <summary>Último veredito de cada disco e da bateria ("chave=veredito"), para avisar só quando piora.</summary>
    public List<string> AlertHealthStates { get; set; } = new();

    // Fans (curvas da placa-mãe)
    public FanSettings Fans { get; set; } = new();
    // Telas LCD
    public string? LcdImage { get; set; }
    public string LcdTarget { get; set; } = "round480";
    /// <summary>Rotação da imagem na tela TURZX (graus).</summary>
    public int TurzxRotation { get; set; }
    /// <summary>Configuração de cada tela, pela chave estável dela (ex.: "tl:1:0" = porta 2, fan 1; "turzx"; "com:COM5"; "file").</summary>
    public Dictionary<string, LcdScreenConfig> LcdScreens { get; set; } = new();

    // Aparência
    /// <summary>Antigo (até a 1.4): só escuro/claro. Lido uma vez para preencher o ThemeMode.</summary>
    public bool LightTheme { get; set; }
    /// <summary>"system" (igual ao Windows), "dark" ou "light". Vazio = configuração antiga, ainda não convertida.</summary>
    public string ThemeMode { get; set; } = "";

    // Overlay
    public string OverlayCorner { get; set; } = "TL";
    public double OverlayScale { get; set; } = 1.0;
    /// <summary>Layout do overlay: "card" (cartão vertical) ou "bar" (barra horizontal compacta).</summary>
    public string OverlayLayout { get; set; } = "card";
    /// <summary>Itens escolhidos para o overlay (chaves de OverlayMetrics); null = padrão.</summary>
    public List<string>? OverlayItems { get; set; }

    /// <summary>Aviso de pasta movida para quarentena (.nao-confiavel-*) e itens descartados na migração segura.</summary>
    public QuarantineNotice? QuarantineNotice { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    internal bool IncompleteLoad { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal IReadOnlyList<string> UnreadableFiles { get; set; } = Array.Empty<string>();

    public static AppSettings Load() => LoadFrom(Folder, Infrastructure.CryptoVault.Default, allowLegacyExternalMigration: true);

    internal static AppSettings LoadFrom(string folder, Infrastructure.CryptoVault vault, bool allowLegacyExternalMigration = false)
    {
        using var settingsLock = AcquireSettingsMutex(folder);
        bool strict = File.Exists(Path.Combine(folder, VaultStrictMarker));
        SweepStaleTemps(folder);

        string mainPath = Path.Combine(folder, "settings.json");
        string backupsPath = Path.Combine(folder, "backups.json");
        string sessionsPath = Path.Combine(folder, "sessions.json");

        bool hasAnyStoreFile =
            File.Exists(mainPath) || File.Exists(mainPath + ".bak")
            || File.Exists(backupsPath) || File.Exists(backupsPath + ".bak")
            || File.Exists(sessionsPath) || File.Exists(sessionsPath + ".bak");

        if (!hasAnyStoreFile && TryRecoverFromQuarantine(folder, vault) is { } recovered)
            return recovered;

        if (allowLegacyExternalMigration && !hasAnyStoreFile)
        {
            MigrateLegacy(LegacyFolder, mainPath);
            MigrateLegacy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ResetExplode"), mainPath);
            hasAnyStoreFile = File.Exists(mainPath) || File.Exists(mainPath + ".bak");
        }

        if (!hasAnyStoreFile)
            return Infrastructure.SettingsMigration.NewInstall(AppUpdater.Current.ToString());

        var unreadable = new List<string>();
        AppSettings? s = ReadPrimaryOrBackup<AppSettings>(vault, mainPath, "settings.json", strict, out bool legacySettings, out bool mainUnreadable);
        if (mainUnreadable) unreadable.Add("settings.json");

        bool settingsMissingOrUnreadable = s is null;
        bool splitMigrated = false;

        var backups = ReadPrimaryOrBackup<AppBackupsDoc>(vault, backupsPath, "backups.json", strict, out _, out bool backupsUnreadable);
        if (backupsUnreadable) unreadable.Add("backups.json");

        var sessions = ReadPrimaryOrBackup<AppSessionsDoc>(vault, sessionsPath, "sessions.json", strict, out _, out bool sessionsUnreadable);
        if (sessionsUnreadable) unreadable.Add("sessions.json");

        if (s is null)
            s = new AppSettings { LastSeenVersion = AppUpdater.Current.ToString() };

        if (backups != null)
            ApplyBackups(s, backups);
        else if (!backupsUnreadable)
            splitMigrated = true;

        if (sessions != null)
            ApplySessions(s, sessions);
        else if (!sessionsUnreadable)
            splitMigrated = true;

        s.IncompleteLoad = settingsMissingOrUnreadable || unreadable.Count > 0;
        s.UnreadableFiles = unreadable;

        if (s.ThemeMode == "") s.ThemeMode = s.LightTheme ? ThemeModes.Light : ThemeModes.System;
        Infrastructure.SettingsMigration.Apply(s);

        if ((legacySettings || splitMigrated) && !settingsMissingOrUnreadable && !backupsUnreadable && !sessionsUnreadable)
        {
            try { s.SaveTo(folder, vault); }
            catch (Exception ex) { Infrastructure.AppLog.Warn("seguranca", ex); }
        }
        else if (legacySettings && !settingsMissingOrUnreadable && !backupsUnreadable && s.TweakBackup.Count > 0)
        {
            try { s.SaveTo(folder, vault); }
            catch (Exception ex) { Infrastructure.AppLog.Warn("seguranca", ex); }
        }
        return s;
    }

    private static T? ReadPrimaryOrBackup<T>(
        Infrastructure.CryptoVault vault, string primaryPath, string logicalContext, bool strict, out bool wasLegacyPlaintext, out bool hadUnreadable) where T : class
    {
        wasLegacyPlaintext = false;
        hadUnreadable = false;
        bool existed = false;
        foreach (var path in new[] { primaryPath, primaryPath + ".bak" })
        {
            try
            {
                if (!File.Exists(path)) continue;
                existed = true;
                // AAD usa o nome lógico (ex.: "settings.json"), nunca ".bak".
                var read = vault.ReadJsonCompat<T>(path, Infrastructure.VaultPurpose.Settings, SaveOptions, logicalContext, allowLegacyPlaintext: !strict);
                if (read.Tampered)
                    Infrastructure.AppLog.Error("seguranca", $"Adulteração ou falha de integridade detectada ao ler {Path.GetFileName(path)}: {read.Error}");
                if (read.Value is { } doc)
                {
                    if (path == primaryPath && read.WasLegacyPlaintext)
                        wasLegacyPlaintext = true;
                    return doc;
                }
            }
            catch (Exception ex) { Infrastructure.AppLog.Warn("settings", ex); }
        }
        if (existed)
        {
            hadUnreadable = true;
            // Existe e não deu para ler (chave do cofre perdida, arquivo corrompido): põe de lado antes que a próxima
            // gravação escreva por cima. Com a chave de volta, dá para recuperar renomeando.
            QuarantineUnreadable(primaryPath);
        }
        return null;
    }

    internal static void QuarantineUnreadable(string primaryPath)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        foreach (var path in new[] { primaryPath, primaryPath + ".bak" })
        {
            try
            {
                if (!File.Exists(path)) continue;
                string target = $"{path}.ilegivel-{stamp}";
                File.Move(path, target);
                Infrastructure.AppLog.Error("settings", $"{Path.GetFileName(path)} não pôde ser lido e foi guardado como {Path.GetFileName(target)}.");
            }
            catch (Exception ex) { Infrastructure.AppLog.Warn("settings", $"Não foi possível pôr de lado {Path.GetFileName(path)}: {ex.Message}"); }
        }
    }

    /// <summary>Apaga sobras de gravações interrompidas (*.tmp.xxxxxxxx com mais de um dia).</summary>
    private static void SweepStaleTemps(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var f in Directory.EnumerateFiles(folder, "*.tmp.*"))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1) && !File.GetAttributes(f).HasFlag(FileAttributes.ReparsePoint))
                    File.Delete(f);
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("settings", $"Limpeza de temporários: {ex.Message}"); }
    }

    private sealed class MutexLease(Mutex mutex) : IDisposable
    {
        public void Dispose()
        {
            try { mutex.ReleaseMutex(); } catch (ApplicationException) { /* o mutex pode já ter sido liberado */ }
            mutex.Dispose();
        }
    }

    private static MutexLease? AcquireSettingsMutex(string folder)
    {
        try
        {
            string full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..16];
            var m = new Mutex(false, @"Local\tHgOptimization.Settings." + hash);
            try
            {
                if (!m.WaitOne(TimeSpan.FromSeconds(10)))
                {
                    m.Dispose();
                    return null;
                }
            }
            catch (AbandonedMutexException) { /* mutex abandonado ainda assim foi adquirido */ }
            return new MutexLease(m);
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Primeira abertura desta versão: traz as configurações da pasta antiga (%AppData%\tHgOptimization, ou do RESET EXPLODE)
    /// para a pasta protegida. Só as que não dão poder a quem escreveu o arquivo: ver <see cref="LegacySettingsMigration"/>.
    /// </summary>
    private static void MigrateLegacy(string old, string targetSettingsPath)
    {
        try
        {
            if (!File.Exists(targetSettingsPath)) LegacySettingsMigration.Run(old, targetSettingsPath);
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("settings", $"MigrateLegacy: {ex.Message}"); }
    }

    // O Modo Jogo salva de uma tarefa de fundo: uma gravação por vez. A mesma trava protege as coleções contra a cópia feita para gravar.
    internal static readonly Lock SaveLock = new();
    private static readonly Lock IoLock = new();
    private readonly Lock _debounceGate = new();
    private System.Threading.Timer? _saveTimer;
    private bool _savePending;
    private long _snapshotRevision;
    private long _writtenRevision;
    // Uma instância só: opções novas a cada Save refazem o cache de tipos do serializador.
    private static readonly JsonSerializerOptions SaveOptions = Infrastructure.ThgJson.Options(indented: true);

    private static List<T>? Copy<T>(List<T>? list) => list == null ? null : new List<T>(list);

    /// <summary>
    /// Toda alteração de lista ou dicionário destas configurações passa por aqui: o Save pode estar copiando em outra thread.
    /// Rápido e sem disco dentro: nunca chamar Save aqui, para ninguém esperar a gravação segurando a trava além do necessário.
    /// O TweakBackup dispensa, porque <see cref="SettingsMap"/> já trava sozinho.
    /// </summary>
    public void Mutate(Action change)
    {
        lock (SaveLock) change();
    }

    /// <summary>
    /// Leitura feita sob a mesma trava do Mutate. O resultado precisa estar pronto na volta: uma consulta LINQ preguiçosa rodaria só
    /// depois, já fora da trava. Para listas, use <see cref="CopyList{T}"/>. Rápido e sem disco dentro, como no Mutate.
    /// </summary>
    public T Read<T>(Func<AppSettings, T> reader)
    {
        lock (SaveLock) return reader(this);
    }

    /// <summary>Cópia que pode ser percorrida em qualquer thread, enquanto outra altera a lista original. O selector pode filtrar: roda inteiro sob a trava.</summary>
    public List<T> CopyList<T>(Func<AppSettings, IEnumerable<T>> selector)
    {
        lock (SaveLock) return selector(this).ToList();
    }

    /// <summary>
    /// Cópia para gravar. Serializar o objeto vivo podia lançar ou gravar um estado pela metade: a cópia sai inteira e nada mais a altera.
    /// Cada lista e dicionário precisa estar aqui: um teste confere, por reflexão, se nenhum foi esquecido. Quem chama segura SaveLock.
    /// </summary>
    internal AppSettings Snapshot()
    {
        var c = (AppSettings)MemberwiseClone();
        c.BenchRuns = Copy(BenchRuns)!;
        c.BenchRecords = Copy(BenchRecords)!;
        c.TweakBackup = TweakBackup == null ? null! : new SettingsMap(TweakBackup);
        c.StartupRemoved = Copy(StartupRemoved)!;
        c.StartupApproved = StartupApproved == null ? null! : StartupApproved.Where(b => b != null).Select(StartupManager.CloneApprovedBackup).ToList();
        c.LightColorOrder = LightColorOrder == null ? null! : new Dictionary<string, string>(LightColorOrder);
        c.GameProfiles = GameProfiles?.ToDictionary(kv => kv.Key, kv => kv.Value?.Copy()!)!;
        c.CustomGames = Copy(CustomGames)!;
        c.SuspendedPids = Copy(SuspendedPids)!;
        c.SuspendedPidNames = SuspendedPidNames != null ? new Dictionary<int, string>(SuspendedPidNames) : new();
        c.BgCorePids = Copy(BgCorePids)!;
        c.ClientDemotedPids = Copy(ClientDemotedPids)!;
        c.StoppedServices = Copy(StoppedServices)!;
        c.Captures = Copy(Captures)!;
        c.BenchLabSessions = Copy(BenchLabSessions)!;
        c.AbComparisons = Copy(AbComparisons)!;
        c.RemovedApps = Copy(RemovedApps)!;
        c.IntelligenceAutoActions = Copy(IntelligenceAutoActions)!;
        c.GameSessions = Copy(GameSessions)!;
        c.BoostSessionTweaks = Copy(BoostSessionTweaks)!;
        c.BoostGpuPrefExes = Copy(BoostGpuPrefExes)!;
        c.GameModePrevRefresh = GameModePrevRefresh != null ? new Dictionary<string, int>(GameModePrevRefresh) : new();
        c.OpenNavGroups = Copy(OpenNavGroups)!;
        c.PinnedSensors = Copy(PinnedSensors)!;
        c.OcProfiles = Copy(OcProfiles)!;
        c.AlertHealthStates = Copy(AlertHealthStates)!;
        c.Fans = Fans?.Copy()!;
        c.LcdScreens = LcdScreens?.ToDictionary(kv => kv.Key, kv => kv.Value?.Copy()!)!;
        c.OverlayItems = Copy(OverlayItems);
        c.QuarantineNotice = QuarantineNotice is null
            ? null
            : new QuarantineNotice(QuarantineNotice.QuarantineFolder, new List<string>(QuarantineNotice.Discarded ?? new()));
        return c;
    }

    /// <summary>JSON do estado atual. A cópia sai sob a trava, então não cruza com nenhuma alteração; serializar depois não precisa dela.</summary>
    internal string SerializeSnapshot()
    {
        AppSettings copy;
        lock (SaveLock) copy = Snapshot();
        return JsonSerializer.Serialize(copy, SaveOptions);
    }

    /// <summary>Agenda gravação com debounce (agrupa alterações rápidas de sliders/controles na UI).</summary>
    public void RequestSave(int delayMs = 350)
    {
        lock (_debounceGate)
        {
            _savePending = true;
            _saveTimer ??= new System.Threading.Timer(_ => FlushSave(), null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
            _saveTimer.Change(Math.Max(50, delayMs), System.Threading.Timeout.Infinite);
        }
    }

    /// <summary>Garante que qualquer gravação pendente agendada por RequestSave foi escrita no disco.</summary>
    public void FlushSave()
    {
        lock (_debounceGate)
        {
            _saveTimer?.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
            if (!_savePending) return;
            _savePending = false;
        }
        try { Save(); }
        catch (Exception ex) { Infrastructure.AppLog.Error("settings", ex); }
    }

    public void Save() => SaveTo(Folder, Infrastructure.CryptoVault.Default);

    internal void SaveTo(string folder, Infrastructure.CryptoVault vault, Action? beforeIoLock = null)
    {
        lock (_debounceGate)
        {
            _savePending = false;
            _saveTimer?.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        }
        long revision;
        AppSettings copy;
        lock (SaveLock)
        {
            revision = ++_snapshotRevision;
            copy = Snapshot();
        }
        var backupsDoc = ExtractBackups(copy);
        var sessionsDoc = ExtractSessions(copy);

        beforeIoLock?.Invoke();

        lock (IoLock)
        {
            if (revision <= _writtenRevision) return;
            using var settingsLock = AcquireSettingsMutex(folder);
            bool CanOverwrite(string file) =>
                !UnreadableFiles.Contains(file, StringComparer.OrdinalIgnoreCase) || !File.Exists(Path.Combine(folder, file));
            if (CanOverwrite("backups.json"))
                vault.WriteJsonAtomic(Path.Combine(folder, "backups.json"), backupsDoc, Infrastructure.VaultPurpose.Settings, SaveOptions, keepBackup: true, contextName: "backups.json");
            if (CanOverwrite("sessions.json"))
                vault.WriteJsonAtomic(Path.Combine(folder, "sessions.json"), sessionsDoc, Infrastructure.VaultPurpose.Settings, SaveOptions, keepBackup: true, contextName: "sessions.json");
            if (CanOverwrite("settings.json"))
                vault.WriteJsonAtomic(Path.Combine(folder, "settings.json"), copy, Infrastructure.VaultPurpose.Settings, SaveOptions, keepBackup: true, contextName: "settings.json");
            string marker = Path.Combine(folder, VaultStrictMarker);
            if (!File.Exists(marker))
            {
                try { File.WriteAllText(marker, "v3"); } catch (IOException) { /* falha de E/S de melhor esforço */ }
            }
            _writtenRevision = revision;
        }
    }

    private const long MaxQuarantineBytes = 16L << 20;

    private static AppSettings? TryRecoverFromQuarantine(string folder, Infrastructure.CryptoVault vault)
    {
        var match = FindQuarantinedUserFolder(folder);
        if (match is null) return null;
        var (qRootDir, qUserDir) = match.Value;

        string settingsFile = Path.Combine(qUserDir, "settings.json");
        string backupsFile = Path.Combine(qUserDir, "backups.json");
        string sessionsFile = Path.Combine(qUserDir, "sessions.json");
        if (!File.Exists(settingsFile) && !File.Exists(backupsFile) && !File.Exists(sessionsFile))
            return null;

        Infrastructure.CryptoVault? qVault = null;
        try
        {
            string keyFile = Path.Combine(qUserDir, "vault.key");
            if (File.Exists(keyFile) && !new FileInfo(keyFile).Attributes.HasFlag(FileAttributes.ReparsePoint))
                qVault = Infrastructure.CryptoVault.ForDirectory(qUserDir, vault.UserSid);

            var loadedSettings = ReadQuarantinedDoc<AppSettings>(qVault, settingsFile, "settings.json");
            var loadedBackups = ReadQuarantinedDoc<AppBackupsDoc>(qVault, backupsFile, "backups.json");
            var loadedSessions = ReadQuarantinedDoc<AppSessionsDoc>(qVault, sessionsFile, "sessions.json");

            if (loadedSettings is null && loadedBackups is null && loadedSessions is null)
            {
                var empty = Infrastructure.SettingsMigration.NewInstall(AppUpdater.Current.ToString());
                empty.QuarantineNotice = new QuarantineNotice(qRootDir, new List<string> { "conteúdo ilegível na pasta em quarentena" });
                try { empty.SaveTo(folder, vault); }
                catch (Exception ex) { Infrastructure.AppLog.Warn("seguranca", ex); }
                return empty;
            }

            var s = loadedSettings ?? new AppSettings();
            if (loadedBackups != null) ApplyBackups(s, loadedBackups);
            if (loadedSessions != null) ApplySessions(s, loadedSessions);

            var discarded = LegacySettingsMigration.DescribeAndSanitize(s);
            if (s.ThemeMode == "") s.ThemeMode = s.LightTheme ? ThemeModes.Light : ThemeModes.System;
            Infrastructure.SettingsMigration.Apply(s);
            s.QuarantineNotice = new QuarantineNotice(qRootDir, discarded);

            try { s.SaveTo(folder, vault); }
            catch (Exception ex) { Infrastructure.AppLog.Warn("seguranca", ex); }
            return s;
        }
        finally
        {
            qVault?.Dispose();
        }
    }

    private static (string QuarantineRoot, string UserFolder)? FindQuarantinedUserFolder(string folder)
    {
        try
        {
            string full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
            var candidates = new List<(string? SearchParent, string Prefix, string RelativeTail)>
            {
                (Path.GetDirectoryName(full), Path.GetFileName(full) + ".nao-confiavel-", ""),
            };
            string? parent1 = Path.GetDirectoryName(full);
            string leaf1 = Path.GetFileName(full);
            if (!string.IsNullOrEmpty(parent1))
            {
                candidates.Add((Path.GetDirectoryName(parent1), Path.GetFileName(parent1) + ".nao-confiavel-", leaf1));
                string? parent2 = Path.GetDirectoryName(parent1);
                string leaf2 = Path.GetFileName(parent1);
                if (!string.IsNullOrEmpty(parent2))
                    candidates.Add((Path.GetDirectoryName(parent2), Path.GetFileName(parent2) + ".nao-confiavel-", Path.Combine(leaf2, leaf1)));
            }

            foreach (var (searchParent, prefix, tail) in candidates)
            {
                if (string.IsNullOrEmpty(searchParent) || !Directory.Exists(searchParent)) continue;
                var dirs = Directory.EnumerateDirectories(searchParent, prefix + "*")
                    .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase);
                foreach (string qRoot in dirs)
                {
                    if (new DirectoryInfo(qRoot).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    string userDir = string.IsNullOrEmpty(tail) ? qRoot : Path.Combine(qRoot, tail);
                    if (!Directory.Exists(userDir) || DduCleaner.PassesThroughReparse(userDir)) continue;
                    if (File.Exists(Path.Combine(userDir, "settings.json"))
                        || File.Exists(Path.Combine(userDir, "backups.json"))
                        || File.Exists(Path.Combine(userDir, "sessions.json")))
                        return (qRoot, userDir);
                }
            }
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("seguranca", $"Busca de quarentena: {ex.Message}"); }
        return null;
    }

    private static T? ReadQuarantinedDoc<T>(Infrastructure.CryptoVault? qVault, string path, string logicalContext) where T : class
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Attributes.HasFlag(FileAttributes.ReparsePoint) || fi.Length >= MaxQuarantineBytes)
                return null;
            byte[] raw = File.ReadAllBytes(path);
            if (Infrastructure.CryptoVault.IsVaultBlob(raw))
            {
                if (qVault is null) return null;
                byte[] plain = qVault.DecryptBytes(raw, Infrastructure.VaultPurpose.Settings, logicalContext);
                try { return JsonSerializer.Deserialize<T>(plain, SaveOptions); }
                finally { CryptographicOperations.ZeroMemory(plain); }
            }
            return JsonSerializer.Deserialize<T>(raw, SaveOptions);
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Warn("seguranca", $"Leitura em quarentena ({Path.GetFileName(path)}): {ex.Message}");
            return null;
        }
    }

    internal sealed class AppBackupsDoc
    {
        public SettingsMap TweakBackup { get; set; } = new();
        public byte[]? ComDbBackup { get; set; }
        public List<StartupBackup> StartupRemoved { get; set; } = new();
        public List<StartupApprovedBackup> StartupApproved { get; set; } = new();
        public List<string> RemovedApps { get; set; } = new();
        public List<string> BoostSessionTweaks { get; set; } = new();
        public List<string> BoostGpuPrefExes { get; set; } = new();
        public List<int> SuspendedPids { get; set; } = new();
        public Dictionary<int, string> SuspendedPidNames { get; set; } = new();
        public List<int> BgCorePids { get; set; } = new();
        public List<int> ClientDemotedPids { get; set; } = new();
        public List<string> StoppedServices { get; set; } = new();
        public int? QuietRestore { get; set; }
        public string? GameModePrevScheme { get; set; }
        public string? GameModePrevOverlay { get; set; }
        public uint? OcAppliedCapMhz { get; set; }
        public DateTime? OcAppliedCapAtUtc { get; set; }
        public string? DduPending { get; set; }
        public PendingDriver? PendingDriver { get; set; }
        public Core.Performance.PendingMeasurement? PendingMeasurement { get; set; }
        public Core.Performance.PendingMeasurement? PendingTimerMeasurement { get; set; }
    }

    internal sealed class AppSessionsDoc
    {
        public List<BenchRun> BenchRuns { get; set; } = new();
        public List<BenchRecord> BenchRecords { get; set; } = new();
        public List<CaptureResult> Captures { get; set; } = new();
        public Core.Benchmark.LabTweakRun? BenchLabTweakRun { get; set; }
        public List<Core.Benchmark.BenchmarkSession> BenchLabSessions { get; set; } = new();
        public List<Core.Benchmark.AbComparison> AbComparisons { get; set; } = new();
        public Core.Benchmark.QuickValidationSnapshot? QuickValidationBefore { get; set; }
        public Core.Benchmark.QuickValidationSnapshot? QuickValidationAfter { get; set; }
        public Core.Benchmark.QuickValidationSnapshot? DriverBaselineSnapshot { get; set; }
        public string? DriverBaseline { get; set; }
        public string? BenchLabExperimentId { get; set; }
        public LatencyResult? LastLatency { get; set; }
        public DateTime? TurboAppliedAt { get; set; }
        public List<GameSessionRecord> GameSessions { get; set; } = new();
        public List<string> IntelligenceAutoActions { get; set; } = new();
    }

    private static AppBackupsDoc ExtractBackups(AppSettings c) => new()
    {
        TweakBackup = c.TweakBackup, ComDbBackup = c.ComDbBackup, StartupRemoved = c.StartupRemoved,
        StartupApproved = c.StartupApproved,
        RemovedApps = c.RemovedApps, BoostSessionTweaks = c.BoostSessionTweaks, BoostGpuPrefExes = c.BoostGpuPrefExes,
        SuspendedPids = c.SuspendedPids, SuspendedPidNames = c.SuspendedPidNames, BgCorePids = c.BgCorePids,
        ClientDemotedPids = c.ClientDemotedPids, StoppedServices = c.StoppedServices, QuietRestore = c.QuietRestore,
        GameModePrevScheme = c.GameModePrevScheme, GameModePrevOverlay = c.GameModePrevOverlay,
        OcAppliedCapMhz = c.OcAppliedCapMhz, OcAppliedCapAtUtc = c.OcAppliedCapAtUtc,
        DduPending = c.DduPending, PendingDriver = c.PendingDriver,
        PendingMeasurement = c.PendingMeasurement, PendingTimerMeasurement = c.PendingTimerMeasurement,
    };

    private static AppSessionsDoc ExtractSessions(AppSettings c) => new()
    {
        BenchRuns = c.BenchRuns, BenchRecords = c.BenchRecords, Captures = c.Captures,
        BenchLabTweakRun = c.BenchLabTweakRun, BenchLabSessions = c.BenchLabSessions, AbComparisons = c.AbComparisons,
        QuickValidationBefore = c.QuickValidationBefore, QuickValidationAfter = c.QuickValidationAfter,
        DriverBaselineSnapshot = c.DriverBaselineSnapshot, DriverBaseline = c.DriverBaseline,
        BenchLabExperimentId = c.BenchLabExperimentId, LastLatency = c.LastLatency,
        TurboAppliedAt = c.TurboAppliedAt, GameSessions = c.GameSessions, IntelligenceAutoActions = c.IntelligenceAutoActions,
    };

    private static void ApplyBackups(AppSettings s, AppBackupsDoc b)
    {
        s.TweakBackup = b.TweakBackup ?? new();
        s.ComDbBackup = b.ComDbBackup;
        s.StartupRemoved = b.StartupRemoved ?? new();
        s.StartupApproved = b.StartupApproved ?? new();
        s.RemovedApps = b.RemovedApps ?? new();
        s.BoostSessionTweaks = b.BoostSessionTweaks ?? new();
        s.BoostGpuPrefExes = b.BoostGpuPrefExes ?? new();
        s.SuspendedPids = b.SuspendedPids ?? new();
        s.SuspendedPidNames = b.SuspendedPidNames ?? new();
        s.BgCorePids = b.BgCorePids ?? new();
        s.ClientDemotedPids = b.ClientDemotedPids ?? new();
        s.StoppedServices = b.StoppedServices ?? new();
        s.QuietRestore = b.QuietRestore;
        s.GameModePrevScheme = b.GameModePrevScheme;
        s.GameModePrevOverlay = b.GameModePrevOverlay;
        s.OcAppliedCapMhz = b.OcAppliedCapMhz;
        s.OcAppliedCapAtUtc = b.OcAppliedCapAtUtc;
        s.DduPending = b.DduPending;
        s.PendingDriver = b.PendingDriver;
        s.PendingMeasurement = b.PendingMeasurement;
        s.PendingTimerMeasurement = b.PendingTimerMeasurement;
    }

    private static void ApplySessions(AppSettings s, AppSessionsDoc d)
    {
        s.BenchRuns = d.BenchRuns ?? new();
        s.BenchRecords = d.BenchRecords ?? new();
        s.Captures = d.Captures ?? new();
        s.BenchLabTweakRun = d.BenchLabTweakRun;
        s.BenchLabSessions = d.BenchLabSessions ?? new();
        s.AbComparisons = d.AbComparisons ?? new();
        s.QuickValidationBefore = d.QuickValidationBefore;
        s.QuickValidationAfter = d.QuickValidationAfter;
        s.DriverBaselineSnapshot = d.DriverBaselineSnapshot;
        s.DriverBaseline = d.DriverBaseline;
        s.BenchLabExperimentId = d.BenchLabExperimentId;
        s.LastLatency = d.LastLatency;
        s.TurboAppliedAt = d.TurboAppliedAt;
        s.GameSessions = d.GameSessions ?? new();
        s.IntelligenceAutoActions = d.IntelligenceAutoActions ?? new();
    }
}

/// <summary>
/// Dicionário que trava sozinho em <see cref="AppSettings.SaveLock"/>. O TweakBackup é alterado de dezenas de pontos, a maioria fora da janela
/// (cada ajuste do Windows). Enumerar percorre uma cópia, então "foreach + Remove" continua valendo. No JSON é um objeto comum, como sempre foi.
/// </summary>
public sealed class SettingsMap : IDictionary<string, string?>
{
    private readonly Dictionary<string, string?> _items = new();

    public SettingsMap() { }

    public SettingsMap(IEnumerable<KeyValuePair<string, string?>> items)
    {
        foreach (var kv in items.ToArray()) _items[kv.Key] = kv.Value;
    }

    public string? this[string key]
    {
        get { lock (AppSettings.SaveLock) return _items[key]; }
        set { lock (AppSettings.SaveLock) _items[key] = value; }
    }

    public ICollection<string> Keys { get { lock (AppSettings.SaveLock) return _items.Keys.ToArray(); } }
    public ICollection<string?> Values { get { lock (AppSettings.SaveLock) return _items.Values.ToArray(); } }
    public int Count { get { lock (AppSettings.SaveLock) return _items.Count; } }
    public bool IsReadOnly => false;

    public void Add(string key, string? value) { lock (AppSettings.SaveLock) _items.Add(key, value); }
    public void Add(KeyValuePair<string, string?> item) => Add(item.Key, item.Value);
    public void Clear() { lock (AppSettings.SaveLock) _items.Clear(); }
    public bool Contains(KeyValuePair<string, string?> item) { lock (AppSettings.SaveLock) return ((ICollection<KeyValuePair<string, string?>>)_items).Contains(item); }
    public bool ContainsKey(string key) { lock (AppSettings.SaveLock) return _items.ContainsKey(key); }
    public void CopyTo(KeyValuePair<string, string?>[] array, int arrayIndex) { lock (AppSettings.SaveLock) ((ICollection<KeyValuePair<string, string?>>)_items).CopyTo(array, arrayIndex); }
    public bool Remove(string key) { lock (AppSettings.SaveLock) return _items.Remove(key); }
    public bool Remove(KeyValuePair<string, string?> item) { lock (AppSettings.SaveLock) return ((ICollection<KeyValuePair<string, string?>>)_items).Remove(item); }
    public bool TryGetValue(string key, out string? value) { lock (AppSettings.SaveLock) return _items.TryGetValue(key, out value); }
    public string? GetValueOrDefault(string key) { lock (AppSettings.SaveLock) return _items.GetValueOrDefault(key); }

    public IEnumerator<KeyValuePair<string, string?>> GetEnumerator()
    {
        KeyValuePair<string, string?>[] copy;
        lock (AppSettings.SaveLock) copy = _items.ToArray();
        return ((IEnumerable<KeyValuePair<string, string?>>)copy).GetEnumerator();
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Migração do settings.json das versões antigas, que ficava em %AppData%. Qualquer programa do usuário, sem administrador,
/// escreve lá: poderia criar o arquivo antes da primeira abertura e o tHg (administrador) traria para a pasta protegida o que
/// executar e restaurar. Por isso vem só este arquivo, e tudo que vira comando, caminho executável ou valor privilegiado fica
/// para trás. Perfis, histórico, preferências e os valores originais dos ajustes comuns continuam vindo.
/// </summary>
internal static class LegacySettingsMigration
{
    private const long MaxBytes = 1 << 20;

    /// <summary>Só o que não vira comando nem caminho: números, marcas como "&lt;ausente&gt;", "valor|gravado", GUIDs, listas.</summary>
    private static readonly System.Text.RegularExpressions.Regex SafeValue =
        new(@"^[\p{L}\p{N} ._:|,;=~<>+{}-]{0,256}\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions MigrationJsonOptions = Infrastructure.ThgJson.Options(indented: true);

    /// <summary>Migra de oldDir para o arquivo target. Devolve true se gravou. Falhas de leitura ou de formato lançam exceção.</summary>
    internal static bool Run(string oldDir, string target)
    {
        var dir = new DirectoryInfo(oldDir);
        if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        var file = new FileInfo(Path.Combine(oldDir, "settings.json"));
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;

        AppSettings? s;
        using (var fs = file.OpenRead())
        {
            if (fs.Length >= MaxBytes) return false;
            s = JsonSerializer.Deserialize<AppSettings>(fs, MigrationJsonOptions);
        }
        if (s == null) return false;
        Sanitize(s);

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string tmp = target + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, MigrationJsonOptions));
        File.Move(tmp, target, overwrite: false);
        return true;
    }

    /// <summary>Descreve o que será descartado por <see cref="Sanitize"/> e aplica a sanitização.</summary>
    internal static List<string> DescribeAndSanitize(AppSettings s)
    {
        Infrastructure.SettingsMigration.EnsureCollections(s);
        var discarded = new List<string>();

        int secCount = s.TweakBackup.Keys.Count(k => k.StartsWith("sec.", StringComparison.Ordinal));
        if (secCount > 0) discarded.Add($"{secCount} cópia(s) do SHIELD (sec.*)");

        int netCount = s.TweakBackup.Keys.Count(k => k.StartsWith("net.", StringComparison.Ordinal));
        if (netCount > 0) discarded.Add($"{netCount} cópia(s) de rede/DNS (net.*)");

        int otherRejected = s.TweakBackup.Count(kv => !kv.Key.StartsWith("sec.", StringComparison.Ordinal)
                                                      && !kv.Key.StartsWith("net.", StringComparison.Ordinal)
                                                      && !KeepBackup(kv.Key, kv.Value));
        if (otherRejected > 0) discarded.Add($"{otherRejected} cópia(s) de ajuste com formato não aceito");

        int startupRejected = s.StartupRemoved.Count(b => b == null || b.Machine || b.Kind == "Folder");
        if (startupRejected > 0) discarded.Add($"{startupRejected} item(ns) de inicialização (máquina/pasta)");

        int startupApprovedRejected = s.StartupApproved.Count(b => !StartupManager.IsValidApprovedBackup(b) || b.Machine);
        if (startupApprovedRejected > 0) discarded.Add($"{startupApprovedRejected} item(ns) de aprovação de inicialização (máquina/inválido)");

        if (s.ComDbBackup != null) discarded.Add("cópia de portas COM");
        if (s.RemovedApps.Count > 0) discarded.Add($"{s.RemovedApps.Count} app(s) removido(s)");
        if (s.PendingDriver != null) discarded.Add("instalador de driver pendente");
        if (!string.IsNullOrEmpty(s.DduPending)) discarded.Add("limpeza DDU agendada");
        if (s.CustomGames.Count > 0) discarded.Add($"{s.CustomGames.Count} jogo(s) manual(is)");
        if (s.GameProfiles.Values.Any(p => p != null && (p.Helpers.Count > 0 || !string.IsNullOrEmpty(p.ExePath) || !string.IsNullOrEmpty(p.Extra))))
            discarded.Add("caminhos/programas auxiliares de jogos");
        if (s.OcProfiles.Any(p => p != null) || s.OcRiskAccepted || s.OcGpuOffsetBeta || !string.IsNullOrEmpty(s.OcRiskHardwareId))
            discarded.Add("perfis/aceite de overclock");
        if (!string.IsNullOrEmpty(s.LcdImage) || s.LcdScreens.Count > 0) discarded.Add("caminhos/telas LCD");
        if (s.PendingMeasurement != null || s.PendingTimerMeasurement != null) discarded.Add("medições pendentes");
        if (s.StoppedServices.Count > 0 || s.SuspendedPids.Count > 0 || s.BgCorePids.Count > 0 || s.ClientDemotedPids.Count > 0
            || !string.IsNullOrEmpty(s.GameModePrevScheme) || !string.IsNullOrEmpty(s.GameModePrevOverlay) || s.GameModePrevRefresh.Count > 0 || s.QuietRestore != null
            || s.BoostSessionTweaks.Count > 0 || s.BoostGpuPrefExes.Count > 0)
            discarded.Add("estado de sessão/serviços anterior");
        if (s.PinnedSensors.Count > 0) discarded.Add("sensores fixados");

        Sanitize(s);
        return discarded;
    }

    /// <summary>Tira o que veio de um lugar em que qualquer programa escreve e o tHg executaria ou restauraria como administrador.</summary>
    internal static void Sanitize(AppSettings s)
    {
        Infrastructure.SettingsMigration.EnsureCollections(s); // um arquivo antigo com "lista": null não pode travar a migração inteira
        s.QuarantineNotice = null;

        // O que o tHg executa ou agenda
        s.PendingDriver = null;
        s.DduPending = null;
        s.CustomGames = new();
        s.RemovedApps = new();
        s.GameModeSuspend = false;
        s.GameModeSuspendList = "Overwolf, AdobeARM, CCXProcess";
        s.OcProfiles = new() { null, null, null, null, null };
        s.OcAutoProfile = -1;
        s.OcRiskAccepted = false;
        s.OcRiskHardwareId = null;
        s.OcGpuOffsetBeta = false;
        s.LcdImage = null;
        s.LcdScreens = new();
        s.BoostSessionTweaks = new();
        s.BoostGpuPrefExes = new();
        s.BenchLabTweakRun = null;
        foreach (var (name, p) in s.GameProfiles.ToList())
        {
            if (p == null) { s.GameProfiles.Remove(name); continue; }
            p.Helpers = new();
            p.ExePath = null; // o launcher acha de novo pela biblioteca de jogos
            p.Extra = "";
        }

        // O que o tHg grava como administrador ao restaurar. StartupManager.Restore moveria um arquivo qualquer para qualquer
        // lugar (Folder) ou criaria um programa de inicialização para todos os usuários (Machine). O registro do próprio
        // usuário fica: quem escreveu o arquivo já consegue gravar lá.
        s.StartupRemoved = s.StartupRemoved.Where(b => b != null && !b.Machine && b.Kind != "Folder").ToList();
        s.StartupApproved = s.StartupApproved.Where(b => StartupManager.IsValidApprovedBackup(b) && !b.Machine).ToList();
        s.ComDbBackup = null;

        // Estado de uma sessão que não existe mais: nestes PIDs e serviços o tHg agiria sem perguntar.
        s.SuspendedPids = new();
        s.SuspendedPidNames = new();
        s.BgCorePids = new();
        s.ClientDemotedPids = new();
        s.StoppedServices = new();
        s.GameModePrevScheme = null;
        s.GameModePrevOverlay = null;
        s.GameModePrevRefresh = new();
        s.QuietRestore = null;

        // Nenhum id vindo de um arquivo antigo aponta para um sensor desta versão.
        s.PinnedSensors = new();
        // Uma medição pendente faz o tHg rodar benchmark e mudar o timer: não pode vir de um lugar em que qualquer programa escreve.
        s.PendingMeasurement = null;
        s.PendingTimerMeasurement = null;

        s.TweakBackup = new SettingsMap(s.TweakBackup.Where(kv => KeepBackup(kv.Key, kv.Value)));
    }

    /// <summary>
    /// "sec." e "net." ficam de fora mesmo com valor bem formado: "sec.uac.lua = d:0" desligaria o UAC no "Desfazer" e
    /// "net.dns" trocaria o DNS. Sem a cópia, o "Desfazer" não muda nada e a proteção continua como está.
    /// </summary>
    private static bool KeepBackup(string key, string? value)
    {
        if (key.StartsWith("sec.", StringComparison.Ordinal) || key.StartsWith("net.", StringComparison.Ordinal)) return false;
        if (key.IndexOfAny(new[] { '"', '\r', '\n' }) >= 0) return false;
        return value == null || SafeValue.IsMatch(value);
    }
}

/// <summary>O que uma tela LCD mostra. Cada tela tem a sua; aplicar numa não muda as outras.</summary>
public sealed class LcdScreenConfig
{
    public string? Image { get; set; }
    public bool Fill { get; set; } = true;
    public bool CpuTemp { get; set; } = true;
    public bool GpuTemp { get; set; } = true;
    public bool CpuLoad { get; set; }
    public bool GpuLoad { get; set; }
    public bool Clock { get; set; }
    public int Brightness { get; set; } = 75;
    /// <summary>Rotação feita na própria imagem (0/90/180/270), sem comando de hardware.</summary>
    public int Rotation { get; set; }
    /// <summary>Último envio confirmado (para mostrar o estado real).</summary>
    public DateTime? LastSent { get; set; }

    internal LcdScreenConfig Copy() => (LcdScreenConfig)MemberwiseClone();

    public LcdOverlayOptions Overlay() => new() { CpuTemp = CpuTemp, GpuTemp = GpuTemp, CpuLoad = CpuLoad, GpuLoad = GpuLoad, Clock = Clock, Fill = Fill };
}

/// <summary>Resolução e formato de uma tela.</summary>
public sealed record LcdTarget(string Key, string Label, int Width, int Height, bool Round);

/// <summary>Valores dos sensores desenhados por cima da imagem.</summary>
public sealed record LcdSensors(float? CpuTemp, float? GpuTemp, float? CpuLoad, float? GpuLoad);

public sealed class LcdOverlayOptions
{
    public bool CpuTemp { get; set; } = true;
    public bool GpuTemp { get; set; } = true;
    public bool CpuLoad { get; set; }
    public bool GpuLoad { get; set; }
    public bool Clock { get; set; }
    public bool Fill { get; set; } = true;
}
