using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ThgOptimization;

public enum TweakImpact { High, Medium, Situational }
public enum TweakSafety { Safe, Moderate, Advanced }

/// <summary>
/// Ajuste do Windows para jogos: lê o estado atual, aplica e guarda o valor original (em AppSettings.TweakBackup)
/// na primeira vez que é alterado, para "Restaurar originais" desfazer tudo.
/// Só ajustes documentados e reversíveis; nada que reduza a segurança (Defender, VBS/HVCI, UAC, Windows Update).
/// </summary>
public sealed class Tweak : INotifyPropertyChanged
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string Effect { get; init; } = "";
    public bool NeedsRestart { get; init; }
    /// <summary>Gasta mais energia: o TURBO não aplica sozinho em notebooks.</summary>
    public bool LaptopCaution { get; init; }
    /// <summary>Peso no TURBO (0 = só informativo, 10 = grande impacto em jogos).</summary>
    public int Weight { get; init; } = 3;
    public TweakImpact Impact { get; init; } = TweakImpact.Medium;
    public TweakSafety Safety { get; init; } = TweakSafety.Safe;
    public bool AntiCheatSafe { get; init; } = true;
    public string EvidenceBadge => Impact switch { TweakImpact.High => "IMPACTO ALTO", TweakImpact.Situational => "SITUACIONAL", _ => "IMPACTO MÉDIO" };
    public string SafetyBadge => AntiCheatSafe ? (Safety == TweakSafety.Safe ? "REVERSÍVEL · ANTI-CHEAT OK" : "AVANÇADO · ANTI-CHEAT OK") : "REVISAR ANTI-CHEAT";
    /// <summary>Existe neste Windows (ex.: recursos só do Windows 11).</summary>
    internal Func<bool> Available { get; init; } = () => true;
    /// <summary>Motivo para NÃO aplicar neste PC (ex.: Ryzen X3D com dois CCDs), ou null.</summary>
    internal Func<string, string?> AvoidFor { get; init; } = _ => null;
    internal bool AvoidDualCcdX3d { get; init; }
    internal bool AvoidHybridCpu { get; init; }
    internal Func<bool?> Read { get; init; } = () => null;
    internal Action<bool, AppSettings> Write { get; init; } = (_, _) => { };
    internal Action<AppSettings> Restore { get; init; } = _ => { };
    /// <summary>Confirma por releitura quais chaves deste ajuste em <see cref="AppSettings.TweakBackup"/> voltaram ao valor guardado.</summary>
    internal Func<AppSettings, IReadOnlyList<string>>? VerifyRestoredKeys { get; init; }

    private bool _isOn;
    public bool IsOn { get => _isOn; set { _isOn = value; Changed(nameof(IsOn)); Changed(nameof(AppliedBadge)); } }
    public string AppliedBadge => _isOn ? "APLICADO" : "";
    private string _status = "";
    public string Status { get => _status; set { _status = value; Changed(nameof(Status)); } }
    public string Badge => NeedsRestart ? "REQUER REINICIAR" : "";

    public void Refresh() => IsOn = Read() ?? false;

    private void Changed(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    public event PropertyChangedEventHandler? PropertyChanged;
}

public static partial class WindowsTweaks
{

    // Subgrupos e configurações do plano de energia (GUIDs documentados pelo powercfg)
    private const string SubUsb = "2a737441-1930-4402-8d77-b2bebba308a3";
    private const string UsbSelectiveSuspend = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";
    private const string SubDisk = "0012ee47-9041-4b5d-9b77-535fba8b1442";
    private const string DiskIdle = "6738e2c4-e8a5-4a42-b16a-e040e769756e";
    private const string SubPcie = "501a4d13-42af-4429-9fd1-a8218c268e20";
    private const string PcieAspm = "ee12f906-d277-404b-b6da-e5fa1a576df5";
    private const string SubProcessor = "54533251-82be-4824-96c1-47b60b740d00";
    private const string CoreParkingMinCores = "0cc5b647-c1df-4637-891a-dec35c318583";
    private const string ThreadDirectorHeteroPolicy = "7f2f5cfa-f10c-4823-b5e1-e93ae85f46b5";
    private const string NvmePrimaryIdleTimeout = "d639518a-e56d-4345-8af2-b9f32fb26109";
    private const string NvmeSecondaryIdleTimeout = "fc95af4d-40e7-4b6d-835a-56d131dbc80e";

    private const string MmcssPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";

    /// <summary>
    /// Ryzen X3D com dois CCDs (7900X3D, 7950X3D, 9900X3D, 9950X3D): o driver da AMD estaciona o CCD sem 3D V-Cache
    /// durante o jogo. Alto desempenho e núcleos sempre acordados atrapalham isso; a AMD recomenda o plano Equilibrado.
    /// </summary>
    public static bool IsDualCcdX3D(string cpu) =>
        System.Text.RegularExpressions.Regex.IsMatch(cpu ?? "", @"\b((7900|7950|9900|9950)X3D|(7945|9955)HX3D)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private const string X3DReason = "Ryzen X3D com dois CCDs: a AMD recomenda o plano Equilibrado para o driver mandar o jogo ao CCD com 3D V-Cache.";
    internal const string DualCcdX3dReason = X3DReason;

    /// <summary>Valores a gravar ao restaurar o mouse: o que havia antes, e o padrão do Windows (1/6/10) onde não havia nada.</summary>
    internal static string[] MouseRestoreValues(IDictionary<string, string?> backup)
    {
        string[] names = { "MouseSpeed", "MouseThreshold1", "MouseThreshold2" };
        string[] defaults = { "1", "6", "10" };
        return names.Select((n, i) => backup.TryGetValue($"mouse.{n}", out var v) && !string.IsNullOrEmpty(v) ? v : defaults[i]).ToArray();
    }

    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>Todos os ajustes disponíveis neste Windows, na ordem em que o TURBO aplica (plano antes das opções do plano).</summary>
    public static List<Tweak> All() => Definitions().Where(t => { try { return t.Available(); } catch { return false; } }).ToList();

    /// <summary>
    /// Catálogo somente de reversão (independente de <see cref="Tweak.Available"/>), reunindo ajustes do Windows,
    /// legados (ex.: inputqueues), Limpeza do Windows ("clean.*") e Competitivo ("comp.*").
    /// Nunca deve ser exibido na tela de aplicação (<see cref="All"/> permanece filtrado).
    /// </summary>
    internal static List<Tweak> RestoreCatalog(AppSettings s)
    {
        var main = Definitions();
        var catalog = new List<Tweak>(main);
        var seen = new HashSet<string>(main.Select(t => t.Id), StringComparer.Ordinal);
        foreach (var t in CleanupTweaks())
            if (seen.Add(t.Id)) catalog.Add(t);
        foreach (var t in CompetitiveDefinitions(main, s))
            if (seen.Add(t.Id)) catalog.Add(t);
        return catalog;
    }

    internal static List<Tweak> Definitions() => new()
    {
        new Tweak
        {
            Id = "power", Title = "Plano de energia para jogos", Weight = 6, LaptopCaution = true, Impact = TweakImpact.High,
            AvoidDualCcdX3d = true,
            AvoidFor = cpu => IsDualCcdX3D(cpu) ? X3DReason : null,
            Description = "Desktop: Desempenho Máximo (Ultimate Performance), o plano que tira até as micro-economias de energia. " +
                          "Notebook: Alto desempenho. A CPU fica pronta para subir o clock na hora.",
            Effect = "Menos engasgos e 1% low melhor, principalmente em jogos que dependem da CPU. Gasta um pouco mais de energia em repouso.",
            Read = () => PowerPlan.IsGamingPlan(ActiveScheme()),
            Write = (on, s) =>
            {
                if (!s.TweakBackup.ContainsKey("power")) s.TweakBackup["power"] = ActiveScheme();
                if (on)
                {
                    string err = PowerPlan.ActivateBest();
                    if (err.Length > 0) throw new InvalidOperationException(err);
                }
                else if (s.TweakBackup["power"] is string prev && !PowerPlan.IsGamingPlan(prev))
                    PowerCfgChecked($"/setactive {SafeGuid(prev)}");
                else PowerCfgChecked($"/setactive {PowerPlan.Balanced}");
            },
            Restore = s => { if (SafeGuid(s.TweakBackup.GetValueOrDefault("power")) is string prev) PowerCfgChecked($"/setactive {prev}"); },
            VerifyRestoredKeys = s =>
                SafeGuid(s.TweakBackup.GetValueOrDefault("power")) is string prev
                && string.Equals(ActiveScheme(), prev, StringComparison.OrdinalIgnoreCase)
                    ? new[] { "power" }
                    : Array.Empty<string>(),
        },
        RegTweak("gamemode", "Modo de Jogo",
            "Dá prioridade ao jogo e evita que o Windows Update instale ou reinicie durante a partida.",
            "Recomendado ligado (é o padrão do Windows 11).",
            Registry.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled", on: 1, off: 0, absentMeansOn: true, weight: 5),
        new Tweak
        {
            Id = "gamedvr", Weight = 6, Impact = TweakImpact.High, Title = "Desativar gravação em segundo plano (Game DVR)",
            Description = "Desliga a captura contínua do Xbox Game Bar, que grava os últimos minutos de jogo o tempo todo.",
            Effect = "Recupera alguns FPS e reduz uso de GPU/disco. Você perde o \"gravar o que aconteceu\" do Game Bar.",
            Read = () => (ReadDword(Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled") ?? 1) == 0 &&
                         (ReadDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled") ?? 1) == 0,
            Write = (on, s) =>
            {
                SetDword(s, "gamedvr.a", Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", on ? 0 : 1);
                SetDword(s, "gamedvr.b", Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", on ? 0 : 1);
            },
            Restore = s =>
            {
                RestoreDword(s, "gamedvr.a", Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled");
                RestoreDword(s, "gamedvr.b", Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled");
            },
            VerifyRestoredKeys = s =>
            {
                var ok = new List<string>();
                if (VerifyDwordBackup(s, "gamedvr.a", Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled")) ok.Add("gamedvr.a");
                if (VerifyDwordBackup(s, "gamedvr.b", Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled")) ok.Add("gamedvr.b");
                return ok;
            },
        },
        RegTweak("hags", "Agendamento de GPU acelerado por hardware",
            "A própria placa de vídeo gerencia sua fila de trabalho, em vez da CPU.",
            "Necessário para o Frame Generation do DLSS 3/4. O efeito no resto depende do jogo e do driver: se surgir engasgo, compare desligado. Requer GPU e driver compatíveis.",
            Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", on: 2, off: 1,
            absentMeansOn: false, needsRestart: true, weight: 5, impact: TweakImpact.Situational, safety: TweakSafety.Moderate),
        new Tweak
        {
            Id = "windowed", Weight = 4, Available = () => IsWindows11, Title = "Otimizações para jogos em janela",
            Description = "Faz jogos DirectX 10/11 em janela ou \"sem bordas\" usarem o modelo de apresentação moderno (flip).",
            Effect = "Menor latência e suporte a VRR/G-Sync em janela. Recurso do Windows 11.",
            Read = () => DxSettings().GetValueOrDefault("SwapEffectUpgradeEnable") == "1",
            Write = (on, s) => SetDxFlag(s, "windowed", "SwapEffectUpgradeEnable", on),
            Restore = s => RestoreDxFlag(s, "windowed", "SwapEffectUpgradeEnable"),
            VerifyRestoredKeys = s => VerifyDxFlagBackup(s, "windowed", "SwapEffectUpgradeEnable") ? new[] { "windowed" } : Array.Empty<string>(),
        },
        new Tweak
        {
            Id = "mouse", Weight = 3, Title = "Desligar aceleração do mouse",
            Description = "Desmarca \"Aprimorar precisão do ponteiro\": o cursor anda sempre a mesma distância para o mesmo movimento.",
            Effect = "Não muda FPS, mas deixa a mira consistente em jogos de tiro.",
            Read = () => ReadString(Registry.CurrentUser, @"Control Panel\Mouse", "MouseSpeed") == "0",
            Write = (on, s) =>
            {
                foreach (var n in new[] { "MouseSpeed", "MouseThreshold1", "MouseThreshold2" })
                    if (!s.TweakBackup.ContainsKey($"mouse.{n}")) s.TweakBackup[$"mouse.{n}"] = ReadString(Registry.CurrentUser, @"Control Panel\Mouse", n);
                var v = on ? new[] { "0", "0", "0" } : new[] { "1", "6", "10" }; // padrão do Windows
                ApplyMouse(v);
            },
            Restore = s =>
            {
                if (!s.TweakBackup.ContainsKey("mouse.MouseSpeed")) return;
                ApplyMouse(MouseRestoreValues(s.TweakBackup));
            },
            VerifyRestoredKeys = s =>
            {
                string[] names = { "MouseSpeed", "MouseThreshold1", "MouseThreshold2" };
                string[] expected = MouseRestoreValues(s.TweakBackup);
                for (int i = 0; i < names.Length; i++)
                    if (ReadString(Registry.CurrentUser, @"Control Panel\Mouse", names[i]) != expected[i])
                        return Array.Empty<string>();
                return s.TweakBackup.Keys.Where(k => k.StartsWith("mouse.", StringComparison.Ordinal)).ToList();
            },
        },
        // ---------------- v0.17 · TURBO ----------------

        PowerSettingTweak("usbsuspend", "Desligar suspensão seletiva de USB",
            "Impede o Windows de pôr portas USB para dormir para economizar energia (vale para o plano de energia ativo).",
            "Pode evitar que mouse, teclado ou headset sem fio desconectem ou engasguem ao sair da suspensão USB. Em notebook, aumenta o consumo na bateria; sem ganho de FPS demonstrado.",
            SubUsb, UsbSelectiveSuspend, on: 0, weight: 3, laptopCaution: true),
        PowerSettingTweak("nvmepm", "Disco / NVMe sem hibernação ociosa e APST reduzido",
            "Define o tempo limite para desligar o disco (Disk Idle Timeout) na tomada como \"Nunca\" (0) no plano de energia ativo.",
            "Pode evitar atrasos ao reativar discos ociosos em alguns cenários; não desativa por si só o APST do controlador NVMe e não garante melhora em streaming ou FPS.",
            SubDisk, DiskIdle, on: 0, weight: 2, laptopCaution: true),
        PowerSettingTweak("nvmeapst", "Latência mínima no NVMe (APST Primary Timeout = 0)",
            "Reduz os timers ocultos de transição de energia autônoma (APST) do controlador NVMe enquanto na tomada.",
            "Pode reduzir a espera de saída de estados ociosos primários (APST) em alguns SSDs; o impacto em carregamento ou FPS depende do hardware e não é garantido.",
            SubDisk, NvmePrimaryIdleTimeout, on: 0, weight: 2, laptopCaution: true),
        PowerSettingTweak("thread.director", "Intel Hybrid: política heterogênea (HETEROPOLICY)",
            "Ajusta o índice AC da política heterogênea (HETEROPOLICY) no plano de energia ativo (mantido como ajuste manual/legado).",
            "Só aparece em CPUs híbridas: este parâmetro altera HETEROPOLICY e não comprova preferência de tarefas curtas por P-cores nem ganho em jogos. Fica fora da seleção automática.",
            SubProcessor, ThreadDirectorHeteroPolicy, on: 0, weight: 0, laptopCaution: true,
            available: () => CpuTopology.IsHybrid, impact: TweakImpact.Situational),
        new Tweak
        {
            Id = "autohdr", Weight = 0, Impact = TweakImpact.Situational, Available = () => IsWindows11, Title = "Desligar Auto HDR no Windows",
            Description = "Desativa o Auto HDR do Windows em jogos DirectX (equivalente a AutoHDREnable=0 em Configurações gráficas).",
            Effect = "Pode evitar conversão de gama/contraste indesejada em jogos SDR quando o Auto HDR está ativo no sistema.",
            Read = () => DxSettings().GetValueOrDefault("AutoHDREnable") == "0",
            Write = (on, s) => SetDxFlag(s, "autohdr", "AutoHDREnable", !on),
            Restore = s => RestoreDxFlag(s, "autohdr", "AutoHDREnable"),
            VerifyRestoredKeys = s => VerifyDxFlagBackup(s, "autohdr", "AutoHDREnable") ? new[] { "autohdr" } : Array.Empty<string>(),
        },
        PowerSettingTweak("pcieaspm", "Desligar economia de energia do PCI Express",
            "Desliga o Link State Power Management: a placa de vídeo e o SSD NVMe não entram em economia no barramento.",
            "Tira pequenas latências ao sair do repouso (engasgos curtos em alguns PCs). Gasta um pouco mais em repouso.",
            SubPcie, PcieAspm, on: 0, weight: 3, laptopCaution: true),
        PowerSettingTweak("coreparking", "Núcleos sempre acordados (sem core parking)",
            "Mantém todos os núcleos da CPU disponíveis no plano de energia ativo, em vez de \"estacionar\" os ociosos.",
            "Ganho costuma ser pequeno e varia por jogo: pode ajudar o 1% low onde threads acordam e dormem o tempo todo. Mais consumo em repouso.",
            SubProcessor, CoreParkingMinCores, on: 100, weight: 1, laptopCaution: true,
            avoidFor: cpu => IsDualCcdX3D(cpu) ? X3DReason + " O core parking é justamente o que faz isso funcionar." : null,
            avoidDualCcdX3d: true, avoidHybridCpu: true,
            impact: TweakImpact.Situational, safety: TweakSafety.Moderate),
        MultiRegTweak("mmcss", "Prioridade multimídia para jogos (MMCSS)",
            "Ajusta parâmetros da categoria MMCSS \"Games\" no registro (SystemResponsiveness, Priority, Scheduling Category e campos legados).",
            "Só pode atuar sobre threads registradas no MMCSS como \"Games\"; GPU Priority e SFIO Priority não têm uso efetivo documentado e o ganho em jogos atuais não é comprovado. Fica opcional e fora do TURBO.",
            weight: 0, needsRestart: true, values: new[] // só vale para threads registradas no MMCSS como "Games": fora do TURBO
            {
                new RegValue(Registry.LocalMachine, MmcssPath, "SystemResponsiveness", 10, 20),
                new RegValue(Registry.LocalMachine, MmcssPath + @"\Tasks\Games", "GPU Priority", 8, 8),
                new RegValue(Registry.LocalMachine, MmcssPath + @"\Tasks\Games", "Priority", 6, 2),
                new RegValue(Registry.LocalMachine, MmcssPath + @"\Tasks\Games", "Scheduling Category", "High", "Medium"),
                new RegValue(Registry.LocalMachine, MmcssPath + @"\Tasks\Games", "SFIO Priority", "High", "Normal"),
            }),
        MultiRegTweak("netthrottle", "Sem limite de rede durante áudio e vídeo",
            "Desliga o NetworkThrottlingIndex, que limita pacotes de rede enquanto algo multimídia toca.",
            "Útil para quem joga com Discord, música ou live aberta. Não aumenta a velocidade da internet.",
            weight: 0, needsRestart: true, values: new[] // sem ganho medido em tráfego de jogo: fora do TURBO
            {
                new RegValue(Registry.LocalMachine, MmcssPath, "NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), 10),
            }),
        MultiRegTweak("timerres", "Resolução de timer pedida pelo jogo vale sempre",
            "No Windows 11, um processo minimizado ou oculto pode perder a resolução de timer solicitada; esta chave (GlobalTimerResolutionRequests) tenta manter o pedido globalmente.",
            "Pode influenciar processos em segundo monitor ou com overlay por cima, mas o efeito em frametime ou FPS não é demonstrado e depende do jogo e do sistema. Só Windows 11.",
            weight: 2, needsRestart: true, available: () => IsWindows11, values: new[]
            {
                new RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel",
                             "GlobalTimerResolutionRequests", 1, null),
            }),
        MultiRegTweak("powerthrottling", "Desligar o limitador de energia de processos",
            "Desliga o Power Throttling (EcoQoS), que joga processos em segundo plano para os núcleos mais lentos e econômicos.",
            "Evita processos serem rebaixados em segundo plano, mas desativa o EcoQoS do Modo Jogo e o thread director em CPUs híbridas. Recomendado manter desligado apenas se notar problema específico.",
            weight: 0, needsRestart: true, laptopCaution: true, values: new[]
            {
                new RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", 1, null),
            }),
        new Tweak
        {
            Id = "vrrwindowed", Weight = 3, Available = () => Environment.OSVersion.Version.Build >= 18362,
            Title = "Taxa de atualização variável em janela (VRR)",
            Description = "Liga a opção do Windows que estende o G-SYNC / FreeSync a jogos DirectX 11 em janela ou sem bordas que não têm suporte próprio.",
            Effect = "Sem tearing e sem o atraso do V-Sync nesses jogos, com monitor compatível. Sem monitor VRR, não muda nada.",
            Read = () => DxSettings().GetValueOrDefault("VRROptimizeEnable") == "1",
            Write = (on, s) => SetDxFlag(s, "vrrwindowed", "VRROptimizeEnable", on),
            Restore = s => RestoreDx(s, "vrrwindowed"),
            VerifyRestoredKeys = s => VerifyDxFlagBackup(s, "vrrwindowed", "VRROptimizeEnable") ? new[] { "vrrwindowed" } : Array.Empty<string>(),
        },
        GpuMsiTweak(),
        IoMsiTweak(),
        MultiRegTweak("mpo", "Desligar o MPO (Multiplane Overlay)",
            "Desliga as camadas de sobreposição da tela (MPO) do Windows, conhecida causa de piscadas e microengasgos em alguns PCs com monitores de taxas diferentes ou com G-SYNC/FreeSync.",
            "Só vale a pena se você tem tela piscando ou engasgos em janela sem borda. Nas versões mais novas do Windows 11 a Microsoft pode ignorar este ajuste. Precisa reiniciar.",
            weight: 0, needsRestart: true, impact: TweakImpact.Situational, safety: TweakSafety.Moderate, values: new[]
            {
                new RegValue(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode", 5, null),
            }),
        MultiRegTweak("deliveryopt", "Windows Update sem enviar para outros PCs",
            "Desliga a Otimização de Entrega em modo ponto a ponto: o Windows para de usar a sua internet para mandar atualizações a outros computadores.",
            "Evita picos de upload que aumentam o ping no meio da partida. As atualizações continuam chegando normalmente pela Microsoft.",
            weight: 2, values: new[]
            {
                new RegValue(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 0, null),
            }),
        MultiRegTweak("stickykeys", "Desligar atalhos de teclas de aderência",
            "Tira o aviso que aparece ao apertar Shift 5 vezes (ou segurar Shift / Num Lock), que minimiza o jogo.",
            "Não muda FPS: acaba com a janela de \"Teclas de Aderência\" no meio da partida. Vale a partir do próximo login.",
            weight: 1, values: new[]
            {
                new RegValue(Registry.CurrentUser, @"Control Panel\Accessibility\StickyKeys", "Flags", "506", "510"),
                new RegValue(Registry.CurrentUser, @"Control Panel\Accessibility\Keyboard Response", "Flags", "122", "126"),
                new RegValue(Registry.CurrentUser, @"Control Panel\Accessibility\ToggleKeys", "Flags", "58", "62"),
            }),
        // Peso 0: ficam fora do TURBO. São opcionais, com efeito não medido; o usuário liga sabendo disso.
        MultiRegTweak("interruptsteering", "EXPERIMENTAL · Sem redistribuição dinâmica de interrupções",
            "Liga o valor InterruptSteeringDisabled do kernel, para o Windows não mover interrupções entre núcleos sozinho. Valor não documentado pela Microsoft.",
            "Efeito não comprovado: só faz sentido junto da afinidade de interrupções da página Competitivo. Compare com o Teste de engasgos antes e depois. Desligar devolve o valor de antes.",
            weight: 0, needsRestart: true, values: new[]
            {
                new RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", "InterruptSteeringDisabled", 1, null),
            }),
        MultiRegTweak("inputqueues", "EXPERIMENTAL · Filas menores de mouse e teclado (descontinuado)",
            "Não é mais oferecido: as filas de dados do mouclass e do kbdclass estão em " + InputQueueSize + " pacotes em vez dos 100 do Windows. Desligue para voltar ao valor de antes.",
            "Em mouse de 4000 a 8000 Hz, 50 pacotes cobrem só de 6 a 12 ms: um engasgo do sistema perde movimento. O ganho nunca foi medido.",
            weight: 0, needsRestart: true, available: () => InputQueueOffered(InputQueuesApplied()), values: new[]
            {
                new RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\mouclass\Parameters", "MouseDataQueueSize", InputQueueSize, null),
                new RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\kbdclass\Parameters", "KeyboardDataQueueSize", InputQueueSize, null),
            }),
    };

    /// <summary>O valor que versões antigas gravavam. Só existe para reconhecer quem já aplicou e deixar desfazer.</summary>
    internal const int InputQueueSize = 50;

    /// <summary>Quem nunca aplicou não vê o ajuste, em nenhuma taxa de mouse. Quem aplicou continua vendo, porque é por aqui que se desfaz.</summary>
    internal static bool InputQueueOffered(bool alreadyApplied) => alreadyApplied;

    private static bool InputQueuesApplied() =>
        Equals(ReadAny(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\mouclass\Parameters", "MouseDataQueueSize"), InputQueueSize)
        || Equals(ReadAny(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\kbdclass\Parameters", "KeyboardDataQueueSize"), InputQueueSize);

    // ------------------------------------------------------------------ Limpeza do Windows (página própria)

    /// <summary>
    /// Limpeza do Windows no estilo do WinUtil, só com itens reversíveis por política do registro: o valor de antes fica
    /// guardado (prefixo "clean.") e "Desfazer" volta tudo. Nada aqui desliga segurança ou atualizações.
    /// </summary>
    public static List<Tweak> CleanupTweaks()
    {
        const string CDM = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
        var list = new List<Tweak>
        {
            MultiRegTweak("clean.copilot", "Desligar o Copilot do Windows",
                "Tira o Copilot da barra de tarefas e o desliga no Windows (o Copilot no navegador continua disponível).",
                "Menos um processo em segundo plano e menos atalhos acidentais durante o jogo.", weight: 1, values: new[]
                {
                    new RegValue(Registry.CurrentUser, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, null),
                    new RegValue(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowCopilotButton", 0, null, Optional: true),
                }),
            MultiRegTweak("clean.recall", "Desligar o Recall (capturas de tela da IA)",
                "Impede o Windows de tirar e guardar capturas da tela para a busca por IA (Copilot+ PCs com Windows 11 24H2 ou mais novo).",
                "Privacidade (senhas e conversas não ficam em capturas) e menos uso de disco e CPU.", weight: 1, values: new[]
                {
                    new RegValue(Registry.CurrentUser, @"Software\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1, null),
                    new RegValue(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1, null),
                }),
            WidgetsTweak(),
            MultiRegTweak("clean.telemetry", "Telemetria do Windows no mínimo",
                "Envia à Microsoft só os dados obrigatórios (no Windows Home o mínimo já é o \"obrigatório\").",
                "Menos uso de disco, CPU e rede em segundo plano. Não afeta atualizações.", weight: 1, values: new[]
                {
                    new RegValue(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0, null),
                }),
            ServiceTweak("clean.diagtrack", "DiagTrack", "Desligar o serviço de telemetria (DiagTrack)",
                "Para o serviço \"Experiências do Usuário Conectado e Telemetria\", que coleta e envia dados de uso.",
                "Um serviço a menos rodando; o Windows funciona normalmente sem ele."),
            MultiRegTweak("clean.ads", "Sem anúncios e sugestões do Windows",
                "Desliga apps instalados sozinhos, sugestões no Iniciar e nas Configurações, dicas e o ID de publicidade.",
                "Evita que o Windows instale jogos e apps de propaganda e use a internet para isso.", weight: 1, values: new[]
                {
                    new RegValue(Registry.CurrentUser, CDM, "SilentInstalledAppsEnabled", 0, null),
                    new RegValue(Registry.CurrentUser, CDM, "SystemPaneSuggestionsEnabled", 0, null),
                    new RegValue(Registry.CurrentUser, CDM, "SoftLandingEnabled", 0, null),
                    new RegValue(Registry.CurrentUser, CDM, "SubscribedContent-338388Enabled", 0, null),
                    new RegValue(Registry.CurrentUser, CDM, "SubscribedContent-338389Enabled", 0, null),
                    new RegValue(Registry.CurrentUser, CDM, "SubscribedContent-353694Enabled", 0, null),
                    new RegValue(Registry.CurrentUser, CDM, "SubscribedContent-353696Enabled", 0, null),
                    new RegValue(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, null),
                }),
            MultiRegTweak("clean.websearch", "Busca do Iniciar sem resultados da internet",
                "A busca do menu Iniciar procura só no PC, sem mandar o que você digita para o Bing.",
                "Busca mais rápida e privada.", weight: 1, values: new[]
                {
                    new RegValue(Registry.CurrentUser, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, null),
                }),
            MultiRegTweak("clean.edge", "Edge sem rodar escondido",
                "Desliga o \"Aumento de desempenho na inicialização\" e o \"Continuar executando em segundo plano\" do Microsoft Edge.",
                "O Edge deixa de ficar aberto escondido usando memória enquanto você joga. Ele abre um pouco mais devagar.", weight: 1, values: new[]
                {
                    new RegValue(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "StartupBoostEnabled", 0, null),
                    new RegValue(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled", 0, null),
                }),
            MultiRegTweak("clean.bgapps", "[EXPERIMENTAL] Apps da Microsoft Store sem rodar em segundo plano",
                "Apps da Store (Clima, Fotos, Telefone…) só rodam quando abertos.",
                "Menos processos de fundo. Cuidado: apps da Store que você usa para notificações (WhatsApp da Store, por exemplo) deixam de avisar com a janela fechada.",
                weight: 0, values: new[]
                {
                    new RegValue(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy", "LetAppsRunInBackground", 2, null),
                }),
        };
        return list;
    }

    private const string DshPath = @"SOFTWARE\Policies\Microsoft\Dsh", FeedsPath = @"SOFTWARE\Policies\Microsoft\Windows\Windows Feeds";

    /// <summary>App dos Widgets (Windows Web Experience Pack) registrado para este usuário? Leitura rápida pelo registro.</summary>
    private static bool WidgetsAppInstalled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        return k?.GetSubKeyNames().Any(n => n.StartsWith("MicrosoftWindows.Client.WebExperience_", StringComparison.OrdinalIgnoreCase)) == true;
    }

    /// <summary>
    /// Widgets: primeiro pela política do Windows (como no Editor de Política de Grupo). Nas versões novas do Windows 11 a
    /// chave dessa política é protegida; aí o app dos Widgets (Windows Web Experience Pack) é removido desta conta, como faz
    /// o WinUtil. Desfazer devolve a política e reinstala o app (da cópia do Windows ou da Microsoft Store).
    /// </summary>
    private static Tweak WidgetsTweak() => new()
    {
        Id = "clean.widgets", Weight = 1,
        Title = "Desligar os Widgets e as notícias da barra de tarefas",
        Description = "Remove o painel de Widgets (Windows 11) e o de notícias e clima (Windows 10).",
        Effect = "O painel fica carregando notícias em segundo plano com um processo do Edge: sai memória e rede. O botão some da barra ao entrar de novo no Windows.",
        Read = () => ReadDword(Registry.LocalMachine, DshPath, "AllowNewsAndInterests") == 0
                     || ReadDword(Registry.LocalMachine, FeedsPath, "EnableFeeds") == 0 && !IsWindows11
                     || IsWindows11 && !WidgetsAppInstalled(),
        Write = (on, s) =>
        {
            if (!on) { RestoreWidgetsCore(s, removeConfirmed: true); return; }
            bool policy = false;
            foreach (var (path, name) in new[] { (DshPath, "AllowNewsAndInterests"), (FeedsPath, "EnableFeeds") })
            {
                try
                {
                    string bk = $"clean.widgets.{name}";
                    if (!s.TweakBackup.ContainsKey(bk)) s.TweakBackup[bk] = EncodeAny(ReadAny(Registry.LocalMachine, path, name));
                    WriteAny(Registry.LocalMachine, path, name, 0);
                    if (path == DshPath) policy = true;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
                {
                    s.TweakBackup.Remove($"clean.widgets.{name}");
                }
            }
            if (!IsWindows11 || policy || !WidgetsAppInstalled()) return;
            // Política bloqueada: remove o app dos Widgets desta conta.
            s.TweakBackup["clean.widgets.appx"] = "removed";
            string r = SecurityAudit.Ps("Get-Process Widgets, WidgetService -ErrorAction SilentlyContinue | Stop-Process -Force; " +
                                        "Get-AppxPackage *WebExperience* | Remove-AppxPackage -ErrorAction Stop; 'ok'", 120_000, returnOutput: true);
            if (!r.Contains("ok") && WidgetsAppInstalled())
            {
                s.TweakBackup.Remove("clean.widgets.appx");
                throw new InvalidOperationException("o Windows bloqueou a política e a remoção do app dos Widgets. " + r.Trim());
            }
        },
        Restore = s => RestoreWidgetsCore(s, removeConfirmed: false),
        VerifyRestoredKeys = s =>
        {
            var ok = new List<string>();
            foreach (var (path, name) in new[] { (DshPath, "AllowNewsAndInterests"), (FeedsPath, "EnableFeeds") })
            {
                string bk = $"clean.widgets.{name}";
                if (s.TweakBackup.TryGetValue(bk, out var prev) && EncodeAny(ReadAny(Registry.LocalMachine, path, name)) == prev)
                    ok.Add(bk);
            }
            if (s.TweakBackup.ContainsKey("clean.widgets.appx") && WidgetsAppInstalled())
                ok.Add("clean.widgets.appx");
            return ok;
        },
    };

    private static void RestoreWidgetsCore(AppSettings s, bool removeConfirmed)
    {
        foreach (var (path, name) in new[] { (DshPath, "AllowNewsAndInterests"), (FeedsPath, "EnableFeeds") })
        {
            string bk = $"clean.widgets.{name}";
            if (s.TweakBackup.TryGetValue(bk, out var prev))
                try
                {
                    WriteAny(Registry.LocalMachine, path, name, DecodeAny(prev));
                    if (removeConfirmed && EncodeAny(ReadAny(Registry.LocalMachine, path, name)) == prev)
                        s.TweakBackup.Remove(bk);
                }
                catch (Exception ex) { Infrastructure.AppLog.Warn("tweaks", $"Restaurar {name}: {ex.Message}"); }
        }
        if (s.TweakBackup.ContainsKey("clean.widgets.appx"))
        {
            if (!WidgetsAppInstalled())
            {
                SecurityAudit.Ps("$p = Get-AppxPackage -AllUsers *WebExperience* | Where-Object InstallLocation | Select-Object -First 1; " +
                                 "if ($p) { Add-AppxPackage -Register (Join-Path $p.InstallLocation 'AppXManifest.xml') -DisableDevelopmentMode }", 180_000);
                string winget = Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Microsoft\WindowsApps\winget.exe");
                if (!WidgetsAppInstalled() && System.IO.File.Exists(winget))
                {
                    try
                    {
                        AppInstaller.VerifyWingetBinary(winget);
                        const string wingetArgs = "install --id 9MSSGKG348SP -s msstore --silent --accept-package-agreements --accept-source-agreements";
                        if (SecureFolder.IsElevated)
                            Unelevated.TryStart(winget, wingetArgs, null).Process?.Dispose();
                        else
                            SecurityAudit.Run(winget, wingetArgs, 300_000);
                    }
                    catch (Exception ex) { Infrastructure.AppLog.Warn("tweaks", $"Reinstalar Widgets: {ex.Message}"); }
                }
            }
            if (removeConfirmed && WidgetsAppInstalled())
                s.TweakBackup.Remove("clean.widgets.appx");
        }
    }

    /// <summary>Serviço do Windows desativado (e parado); desfazer volta o tipo de início anterior.</summary>
    private static Tweak ServiceTweak(string id, string service, string title, string desc, string effect) => new()
    {
        Id = id, Title = title, Description = desc, Effect = effect, Weight = 1,
        Read = () => ReadDword(Registry.LocalMachine, $@"SYSTEM\CurrentControlSet\Services\{service}", "Start") == 4,
        Write = (on, s) =>
        {
            string path = $@"SYSTEM\CurrentControlSet\Services\{service}";
            if (!s.TweakBackup.ContainsKey(id)) { s.TweakBackup[id] = ReadDword(Registry.LocalMachine, path, "Start")?.ToString() ?? "2"; s.Save(); }
            if (on)
            {
                var (stopCode, stopOut) = SecurityAudit.Run("sc.exe", $"stop {service}", 20_000);
                if (stopCode is not (0 or 1062))
                    throw new InvalidOperationException($"sc stop {service} falhou ({stopCode}): {stopOut}");
                var (cfgCode, cfgOut) = SecurityAudit.Run("sc.exe", $"config {service} start= disabled", 20_000);
                if (cfgCode != 0)
                    throw new InvalidOperationException($"sc config {service} falhou ({cfgCode}): {cfgOut}");
            }
            else
            {
                string prev = s.TweakBackup[id] ?? "2";
                var (cfgCode, cfgOut) = SecurityAudit.Run("sc.exe", $"config {service} start= {(prev == "3" ? "demand" : prev == "4" ? "disabled" : "auto")}", 20_000);
                if (cfgCode != 0)
                    throw new InvalidOperationException($"sc config {service} falhou ({cfgCode}): {cfgOut}");
                if (prev != "4")
                {
                    var (startCode, startOut) = SecurityAudit.Run("sc.exe", $"start {service}", 20_000);
                    if (startCode is not (0 or 1056))
                        throw new InvalidOperationException($"sc start {service} falhou ({startCode}): {startOut}");
                }
            }
        },
        Restore = s =>
        {
            if (s.TweakBackup.GetValueOrDefault(id) is not string prev) return;
            var (cfgCode, cfgOut) = SecurityAudit.Run("sc.exe", $"config {service} start= {(prev == "3" ? "demand" : prev == "4" ? "disabled" : "auto")}", 20_000);
            if (cfgCode != 0)
                throw new InvalidOperationException($"sc config {service} falhou ({cfgCode}): {cfgOut}");
            if (prev != "4")
            {
                var (startCode, startOut) = SecurityAudit.Run("sc.exe", $"start {service}", 20_000);
                if (startCode is not (0 or 1056))
                    throw new InvalidOperationException($"sc start {service} falhou ({startCode}): {startOut}");
            }
        },
        VerifyRestoredKeys = s =>
            s.TweakBackup.GetValueOrDefault(id) is string prev
            && int.TryParse(prev, out int expected)
            && ReadDword(Registry.LocalMachine, $@"SYSTEM\CurrentControlSet\Services\{service}", "Start") == expected
                ? new[] { id }
                : Array.Empty<string>(),
    };

    /// <summary>
    /// Restaura cada ajuste, na ordem dada, e devolve o título dos que falharam (com o motivo no registro). Quem chama só apaga
    /// as cópias dos valores originais quando a lista volta vazia: cópia apagada depois de uma falha é valor original perdido.
    /// Restaurar de novo é seguro: cada ajuste regrava o valor guardado.
    /// </summary>
    internal static List<string> RestoreEach(IEnumerable<Tweak> tweaks, AppSettings s)
    {
        var failed = new List<string>();
        foreach (var t in tweaks)
            if (!TryRestoreStep(t.Id, () => t.Restore(s))) failed.Add(t.Title.Length > 0 ? t.Title : t.Id);
        return failed;
    }

    internal static bool TryRestoreStep(string what, Action step)
    {
        try { step(); return true; }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Error("restaurar", $"{what}: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Texto para a tela quando parte da restauração falhou.</summary>
    internal static string DescribeRestoreFailure(IReadOnlyCollection<string> failed) =>
        $"Não foi possível restaurar: {string.Join("; ", failed.Take(4))}{(failed.Count > 4 ? $" e mais {failed.Count - 4}" : "")}. " +
        "Os valores originais continuam guardados: tente desfazer de novo (como administrador).";

    internal static bool BackupMatchesTweak(string backupKey, string tweakId) =>
        backupKey == tweakId
        || backupKey.StartsWith(tweakId + ".", StringComparison.Ordinal)
        || backupKey.StartsWith(tweakId + "@", StringComparison.Ordinal);

    private static string DescribeUnmatchedKeys(IReadOnlyList<string> unmatched) =>
        $"Sem restaurador disponível para: {string.Join(", ", unmatched.Take(4))}" +
        (unmatched.Count > 4 ? $" e mais {unmatched.Count - 4}" : "");

    internal static List<string> RestoreConfirmedTweaks(
        IEnumerable<Tweak> tweaks,
        AppSettings s,
        Func<string, bool> keyFilter,
        out List<string> restoredKeys)
    {
        var failed = new List<string>();
        var restored = new List<string>();
        var list = tweaks.ToList();
        foreach (var t in Enumerable.Reverse(list))
        {
            var matching = s.TweakBackup.Keys
                .Where(k => keyFilter(k) && BackupMatchesTweak(k, t.Id))
                .ToList();
            if (matching.Count == 0) continue;

            if (!TryRestoreStep(t.Id, () => t.Restore(s)))
            {
                failed.Add(t.Title.Length > 0 ? t.Title : t.Id);
                continue;
            }

            IReadOnlyList<string> confirmed;
            try
            {
                confirmed = t.VerifyRestoredKeys?.Invoke(s) ?? Array.Empty<string>();
            }
            catch (Exception ex)
            {
                Infrastructure.AppLog.Error("restaurar", $"{t.Id} (releitura): {ex.GetType().Name}: {ex.Message}");
                failed.Add(t.Title.Length > 0 ? t.Title : t.Id);
                continue;
            }

            var confirmedSet = confirmed
                .Where(k => keyFilter(k) && BackupMatchesTweak(k, t.Id) && s.TweakBackup.ContainsKey(k))
                .ToHashSet(StringComparer.Ordinal);
            foreach (var k in confirmedSet)
            {
                s.TweakBackup.Remove(k);
                restored.Add(k);
            }

            if (matching.Any(k => !confirmedSet.Contains(k)))
                failed.Add(t.Title.Length > 0 ? t.Title : t.Id);
        }

        var unmatched = s.TweakBackup.Keys
            .Where(k => keyFilter(k) && !list.Any(t => BackupMatchesTweak(k, t.Id)))
            .ToList();
        if (unmatched.Count > 0)
            failed.Add(DescribeUnmatchedKeys(unmatched));

        restoredKeys = restored;
        return failed;
    }

    internal static IReadOnlyList<string> RestoreCleanupConfirmed(IEnumerable<Tweak> tweaks, AppSettings s, out List<string> restoredKeys)
    {
        var failed = RestoreConfirmedTweaks(tweaks, s, k => k.StartsWith("clean.", StringComparison.Ordinal), out restoredKeys);
        s.Save();
        return failed;
    }

    /// <summary>Volta tudo que a página Limpeza do Windows alterou. Devolve o que não voltou (vazio = tudo restaurado).</summary>
    public static IReadOnlyList<string> RestoreCleanup(IEnumerable<Tweak> tweaks, AppSettings s)
    {
        var failed = RestoreCleanupCore(tweaks, s);
        s.Save();
        return failed;
    }

    /// <summary>A restauração sem gravar o settings.json (os testes não tocam nas configurações reais).</summary>
    internal static IReadOnlyList<string> RestoreCleanupCore(IEnumerable<Tweak> tweaks, AppSettings s)
    {
        var list = tweaks.ToList();
        var failed = RestoreEach(Enumerable.Reverse(list), s);
        var unmatched = s.TweakBackup.Keys
            .Where(k => k.StartsWith("clean.", StringComparison.Ordinal) && !list.Any(t => BackupMatchesTweak(k, t.Id)))
            .ToList();
        if (unmatched.Count > 0)
            failed.Add(DescribeUnmatchedKeys(unmatched));
        if (failed.Count == 0)
            foreach (var k in s.TweakBackup.Keys
                .Where(k => k.StartsWith("clean.", StringComparison.Ordinal) && list.Any(t => BackupMatchesTweak(k, t.Id)))
                .ToList())
                s.TweakBackup.Remove(k);
        return failed;
    }

    /// <summary>Restaura somente os ajustes do grupo Windows (não mexe em monitores nem cópias de outras páginas).</summary>
    internal static IReadOnlyList<string> RestoreWindowsOnlyConfirmed(IEnumerable<Tweak> tweaks, AppSettings s, out List<string> restoredKeys)
    {
        var failed = RestoreConfirmedTweaks(
            tweaks,
            s,
            k => Core.Performance.RecoveryCenter.GroupOf(k) == Core.Performance.RecoveryCenter.Windows,
            out restoredKeys);
        s.Save();
        return failed;
    }

    public static IReadOnlyList<string> RestoreWindowsOnly(IEnumerable<Tweak> tweaks, AppSettings s) =>
        RestoreWindowsOnlyConfirmed(tweaks, s, out _);

    /// <summary>
    /// Desfaz tudo que foi alterado pelo app (valores guardados antes da primeira alteração).
    /// Devolve o que não voltou (vazio = tudo restaurado); nesse caso as cópias dos valores originais ficam para outra tentativa.
    /// </summary>
    public static IReadOnlyList<string> RestoreAll(IEnumerable<Tweak> tweaks, AppSettings s)
    {
        var failed = RestoreAllCore(tweaks, s, DisplayTuner.RestoreAll);
        s.Save();
        return failed;
    }

    internal static IReadOnlyList<string> RestoreAllCore(IEnumerable<Tweak> tweaks, AppSettings s, Action<AppSettings> restoreDisplays)
    {
        var list = tweaks.ToList();
        // Ordem inversa: as opções do plano de energia voltam antes de o plano original ser reativado.
        var failed = RestoreEach(Enumerable.Reverse(list), s);
        var unmatched = s.TweakBackup.Keys
            .Where(k => !IsOtherPageKey(k) && !k.StartsWith("display.", StringComparison.Ordinal) && !list.Any(t => BackupMatchesTweak(k, t.Id)))
            .ToList();
        if (unmatched.Count > 0)
            failed.Add(DescribeUnmatchedKeys(unmatched));
        bool tweaksOk = failed.Count == 0;
        // As taxas dos monitores têm as próprias cópias ("display."): DisplayTuner tira cada uma só quando o monitor aceitou.
        bool displayOk = TryRestoreStep("display", () => restoreDisplays(s));
        if (!displayOk || s.TweakBackup.Keys.Any(k => k.StartsWith("display."))) failed.Add("Taxa de atualização dos monitores");
        // Cópias de outras páginas ficam: SHIELD ("sec."), perfis do driver ("nv.") e DDU ("ddu.") têm o próprio desfazer.
        if (tweaksOk)
            foreach (var key in s.TweakBackup.Keys
                .Where(k => !IsOtherPageKey(k) && !k.StartsWith("display.", StringComparison.Ordinal) && list.Any(t => BackupMatchesTweak(k, t.Id)))
                .ToList())
                s.TweakBackup.Remove(key);
        return failed;
    }

    public static bool IsOtherPageKey(string k) =>
        Core.Performance.RecoveryCenter.GroupOf(k) != Core.Performance.RecoveryCenter.Windows;

    // ------------------------------------------------------------------ registro

    private static Tweak RegTweak(string id, string title, string desc, string effect, RegistryKey hive, string path, string name,
                                  int on, int off, bool absentMeansOn, bool needsRestart = false, int weight = 3,
                                  TweakImpact? impact = null, TweakSafety safety = TweakSafety.Safe) => new()
    {
        Id = id, Title = title, Description = desc, Effect = effect, NeedsRestart = needsRestart, Weight = weight,
        Impact = impact ?? (weight >= 5 ? TweakImpact.High : weight == 0 ? TweakImpact.Situational : TweakImpact.Medium),
        Safety = safety,
        Read = () => (ReadDword(hive, path, name) is int v) ? v == on : absentMeansOn,
        Write = (enable, s) => SetDword(s, id, hive, path, name, enable ? on : off),
        Restore = s => RestoreDword(s, id, hive, path, name),
        VerifyRestoredKeys = s => VerifyDwordBackup(s, id, hive, path, name) ? new[] { id } : Array.Empty<string>(),
    };

    /// <summary>Um valor do registro: o que o ajuste grava (On) e o padrão do Windows (Default; null = o valor não existe).</summary>
    /// <summary>Optional: valor de conforto (ex.: botão da barra); se o Windows proteger a chave, o ajuste vale mesmo sem ele.</summary>
    private sealed record RegValue(RegistryKey Hive, string Path, string Name, object On, object? Default, bool Optional = false)
    {
        public string Key => $"{Name}@{Path}";
    }

    /// <summary>Ajuste com vários valores do registro (DWORD ou texto). Ligado = todos com o valor On.</summary>
    private static Tweak MultiRegTweak(string id, string title, string desc, string effect, RegValue[] values, int weight = 3,
                                       bool needsRestart = false, bool laptopCaution = false, Func<bool>? available = null,
                                       TweakImpact? impact = null, TweakSafety safety = TweakSafety.Safe) => new()
    {
        Id = id, Title = title, Description = desc, Effect = effect, NeedsRestart = needsRestart, Weight = weight,
        Impact = impact ?? (weight >= 5 ? TweakImpact.High : weight == 0 ? TweakImpact.Situational : TweakImpact.Medium),
        Safety = safety,
        LaptopCaution = laptopCaution, Available = available ?? (() => true),
        Read = () => values.Where(v => !v.Optional).All(v => Equals(ReadAny(v.Hive, v.Path, v.Name), v.On)),
        Write = (on, s) =>
        {
            foreach (var v in values)
            {
                string bk = $"{id}.{v.Key}";
                try
                {
                    if (!s.TweakBackup.ContainsKey(bk)) { s.TweakBackup[bk] = EncodeAny(ReadAny(v.Hive, v.Path, v.Name)); s.Save(); }
                    // Desligar: volta ao valor de antes do app; sem cópia, ao padrão do Windows.
                    object? target = on ? v.On : (DecodeAny(s.TweakBackup[bk]) is { } prev && !Equals(prev, v.On) ? prev : v.Default);
                    WriteAny(v.Hive, v.Path, v.Name, target);
                }
                catch (Exception ex) when (v.Optional && ex is UnauthorizedAccessException or System.Security.SecurityException)
                {
                    s.TweakBackup.Remove(bk); // chave protegida pelo Windows: segue sem ela
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
                {
                    throw new UnauthorizedAccessException($"o Windows protege a chave {v.Path}\\{v.Name} contra alterações de programas.");
                }
            }
        },
        Restore = s =>
        {
            foreach (var v in values)
                if (s.TweakBackup.TryGetValue($"{id}.{v.Key}", out var prev))
                    try { WriteAny(v.Hive, v.Path, v.Name, DecodeAny(prev)); } catch when (v.Optional) { }
        },
        VerifyRestoredKeys = s =>
        {
            var ok = new List<string>();
            foreach (var v in values)
            {
                string bk = $"{id}.{v.Key}";
                if (!s.TweakBackup.TryGetValue(bk, out var prev)) continue;
                try
                {
                    if (EncodeAny(ReadAny(v.Hive, v.Path, v.Name)) == prev)
                        ok.Add(bk);
                }
                catch { }
            }
            return ok;
        },
    };

    private static object? ReadAny(RegistryKey hive, string path, string name)
    {
        using var k = hive.OpenSubKey(path);
        if (k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } o) return null;
        return k.GetValueKind(name) switch
        {
            RegistryValueKind.DWord => (int)o,
            RegistryValueKind.String => (string)o,
            // Outros tipos voltam como eram (QWORD, binário, multi-texto, texto expansível) em vez de virar texto comum.
            var kind => new RawValue(kind, o),
        };
    }

    private static void WriteAny(RegistryKey hive, string path, string name, object? value)
    {
        using var k = hive.CreateSubKey(path);
        switch (value)
        {
            case null: k.DeleteValue(name, false); break;
            case int i: k.SetValue(name, i, RegistryValueKind.DWord); break;
            case RawValue r: k.SetValue(name, r.Data, r.Kind); break;
            default: k.SetValue(name, value.ToString()!, RegistryValueKind.String); break;
        }
    }

    /// <summary>Valor do registro de tipo diferente de DWORD/texto, guardado com o tipo original.</summary>
    private sealed record RawValue(RegistryValueKind Kind, object Data)
    {
        public override string ToString() => Data switch { byte[] b => Convert.ToHexString(b), string[] m => string.Join("\0", m), var d => d.ToString()! };
    }

    private static string EncodeAny(object? v) => v switch
    {
        null => "<ausente>",
        int i => $"d:{i}",
        RawValue { Kind: RegistryValueKind.QWord, Data: long q } => $"q:{q}",
        RawValue { Kind: RegistryValueKind.Binary, Data: byte[] b } => $"b:{Convert.ToHexString(b)}",
        RawValue { Kind: RegistryValueKind.MultiString, Data: string[] m } => $"m:{System.Text.Json.JsonSerializer.Serialize(m)}",
        RawValue { Kind: RegistryValueKind.ExpandString, Data: string e } => $"e:{e}",
        _ => $"s:{v}",
    };

    private static object? DecodeAny(string? s) => s switch
    {
        null or "<ausente>" => null,
        _ when s.StartsWith("d:") => int.Parse(s[2..]),
        _ when s.StartsWith("s:") => s[2..],
        _ when s.StartsWith("q:") => new RawValue(RegistryValueKind.QWord, long.Parse(s[2..])),
        _ when s.StartsWith("b:") => new RawValue(RegistryValueKind.Binary, Convert.FromHexString(s[2..])),
        _ when s.StartsWith("m:") => new RawValue(RegistryValueKind.MultiString, System.Text.Json.JsonSerializer.Deserialize<string[]>(s[2..])!),
        _ when s.StartsWith("e:") => new RawValue(RegistryValueKind.ExpandString, s[2..]),
        _ => s,
    };

    // ------------------------------------------------------------------ opções do plano de energia

    /// <summary>
    /// Ajuste de uma opção do plano de energia ativo (valor "na tomada"). A cópia guarda o GUID do plano junto, para
    /// restaurar no plano certo mesmo que outro esteja ativo depois.
    /// </summary>
    private static Tweak PowerSettingTweak(string id, string title, string desc, string effect, string sub, string setting, int on,
                                           int weight = 3, bool laptopCaution = false, Func<string, string?>? avoidFor = null,
                                           TweakImpact? impact = null, TweakSafety safety = TweakSafety.Safe, Func<bool>? available = null,
                                           bool avoidDualCcdX3d = false, bool avoidHybridCpu = false) => new()
    {
        Id = id, Title = title, Description = desc, Effect = effect, Weight = weight, LaptopCaution = laptopCaution,
        Impact = impact ?? (weight >= 5 ? TweakImpact.High : weight == 0 ? TweakImpact.Situational : TweakImpact.Medium),
        Safety = safety,
        Available = available ?? (() => true),
        AvoidFor = avoidFor ?? (_ => null),
        AvoidDualCcdX3d = avoidDualCcdX3d,
        AvoidHybridCpu = avoidHybridCpu,
        Read = () => AcIndex("scheme_current", sub, setting) is int v ? v == on : null,
        Write = (enable, s) =>
        {
            string scheme = ActiveScheme() ?? "scheme_current";
            string bk = $"{id}.{scheme}";
            if (!s.TweakBackup.ContainsKey(bk) && AcIndex(scheme, sub, setting) is int cur) { s.TweakBackup[bk] = cur.ToString(); s.Save(); }
            // TryParse: a cópia vem de um arquivo; valor ilegível volta ao padrão do Windows em vez de derrubar o ajuste.
            int value = enable ? on : (int.TryParse(s.TweakBackup.GetValueOrDefault(bk), out int prev) && prev != on ? prev : DefaultOff(on));
            string? schemeOrNull = scheme == "scheme_current" ? null : scheme;
            if (!Infrastructure.PowerApi.WriteAc(schemeOrNull, sub, setting, (uint)value))
            {
                PowerCfgChecked($"/setacvalueindex {scheme} {sub} {setting} {value}");
                PowerCfgChecked("/setactive scheme_current"); // aplica na hora
            }
        },
        Restore = s =>
        {
            var matches = s.TweakBackup.Where(kv => kv.Key.StartsWith(id + ".")).ToList();
            if (matches.Count == 0) return;
            foreach (var (key, prev) in matches)
            {
                if (prev is null) continue;
                if (SafeGuid(key[(id.Length + 1)..]) is not string scheme || !int.TryParse(prev, out int v)) continue; // valor alterado fora do app
                string? schemeOrNull = scheme == "scheme_current" ? null : scheme;
                if (!Infrastructure.PowerApi.WriteAc(schemeOrNull, sub, setting, (uint)v))
                    PowerCfgChecked($"/setacvalueindex {scheme} {sub} {setting} {v}");
            }
            if (!Infrastructure.PowerApi.SetActiveScheme(ActiveScheme() ?? ""))
                PowerCfgChecked("/setactive scheme_current");
        },
        VerifyRestoredKeys = s =>
        {
            var ok = new List<string>();
            foreach (var (key, prev) in s.TweakBackup.Where(kv => kv.Key.StartsWith(id + ".")).ToList())
            {
                if (prev is null) continue;
                if (SafeGuid(key[(id.Length + 1)..]) is not string scheme || !int.TryParse(prev, out int v)) continue;
                if (AcIndex(scheme, sub, setting) == v) ok.Add(key);
            }
            return ok;
        },
    };

    /// <summary>Sem cópia guardada, "desligar" volta ao padrão do Windows: suspensão USB e ASPM ligados, core parking livre.</summary>
    private static int DefaultOff(int on) => on == 100 ? 0 : 1;

    /// <summary>
    /// Índice atual "na tomada" de uma opção. A saída do powercfg é traduzida, mas termina sempre com duas linhas
    /// 0x........: a penúltima é o valor na tomada (AC) e a última na bateria (DC).
    /// </summary>
    private static int? AcIndex(string scheme, string sub, string setting)
    {
        if (Infrastructure.PowerApi.ReadAc(scheme == "scheme_current" ? null : scheme, sub, setting) is int native) return native;
        var hex = System.Text.RegularExpressions.Regex.Matches(PowerCfg($"/qh {scheme} {sub} {setting}"), @"0x([0-9a-fA-F]{8})");
        if (hex.Count < 2) return null;
        return Convert.ToInt32(hex[^2].Groups[1].Value, 16);
    }

    private static int? ReadDword(RegistryKey hive, string path, string name)
    {
        using var k = hive.OpenSubKey(path);
        return k?.GetValue(name) is int v ? v : null;
    }

    private static string? ReadString(RegistryKey hive, string path, string name)
    {
        using var k = hive.OpenSubKey(path);
        return k?.GetValue(name)?.ToString();
    }

    private static void SetDword(AppSettings s, string backupKey, RegistryKey hive, string path, string name, int value)
    {
        if (!s.TweakBackup.ContainsKey(backupKey))
        {
            s.TweakBackup[backupKey] = ReadDword(hive, path, name)?.ToString() ?? "<ausente>";
            s.Save(); // a cópia vai para o disco antes de mexer no registro: um crash no meio não perde o valor original
        }
        using var k = hive.CreateSubKey(path);
        k.SetValue(name, value, RegistryValueKind.DWord);
    }

    private static void RestoreDword(AppSettings s, string backupKey, RegistryKey hive, string path, string name)
    {
        if (s.TweakBackup.GetValueOrDefault(backupKey) is not string prev) return;
        using var k = hive.CreateSubKey(path);
        if (prev == "<ausente>") k.DeleteValue(name, false);
        else if (int.TryParse(prev, out int v)) k.SetValue(name, v, RegistryValueKind.DWord);
    }

    private static bool VerifyDwordBackup(AppSettings s, string backupKey, RegistryKey hive, string path, string name)
    {
        if (s.TweakBackup.GetValueOrDefault(backupKey) is not string prev) return false;
        int? current = ReadDword(hive, path, name);
        if (prev == "<ausente>") return current == null;
        return int.TryParse(prev, out int expected) && current == expected;
    }

    private static bool VerifyDxFlagBackup(AppSettings s, string id, string flag)
    {
        if (s.TweakBackup.GetValueOrDefault(id) is not string prev) return false;
        if (prev.Contains('='))
            return (ReadString(Registry.CurrentUser, DxPath, "DirectXUserGlobalSettings") ?? "") == prev;
        var current = DxSettings().GetValueOrDefault(flag);
        return prev == "<ausente>" ? current == null : current == prev;
    }

    private const string DxPath = @"Software\Microsoft\DirectX\UserGpuPreferences";

    /// <summary>"Chave=Valor;Chave=Valor;" → dicionário (o valor pode ter outras opções do usuário, que preservamos).</summary>
    private static Dictionary<string, string> DxSettings()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var k = Registry.CurrentUser.OpenSubKey(DxPath);
        string raw = k?.GetValue("DirectXUserGlobalSettings") as string ?? "";
        foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length == 2) d[kv[0].Trim()] = kv[1].Trim();
        }
        return d;
    }

    private static void SetDxFlag(AppSettings s, string id, string flag, bool on)
    {
        if (!s.TweakBackup.ContainsKey(id))
        {
            s.TweakBackup[id] = DxSettings().GetValueOrDefault(flag) ?? "<ausente>";
            s.Save();
        }
        var d = DxSettings();
        d[flag] = on ? "1" : "0";
        using var k = Registry.CurrentUser.CreateSubKey(DxPath);
        k.SetValue("DirectXUserGlobalSettings", string.Concat(d.Select(kv => $"{kv.Key}={kv.Value};")));
    }

    private static void RestoreDx(AppSettings s, string id) => RestoreDxFlag(s, id, "VRROptimizeEnable");

    private static void RestoreDxFlag(AppSettings s, string id, string flag)
    {
        if (s.TweakBackup.GetValueOrDefault(id) is not string prev) return;
        using var k = Registry.CurrentUser.CreateSubKey(DxPath);
        if (prev.Contains('='))
        {
            // Backup legado com a string inteira: preserva compatibilidade ao restaurar.
            k.SetValue("DirectXUserGlobalSettings", prev);
            return;
        }
        var d = DxSettings();
        if (prev == "<ausente>") d.Remove(flag);
        else d[flag] = prev;
        if (d.Count == 0) k.DeleteValue("DirectXUserGlobalSettings", false);
        else k.SetValue("DirectXUserGlobalSettings", string.Concat(d.Select(kv => $"{kv.Key}={kv.Value};")));
    }

    // ------------------------------------------------------------------ interrupções da placa de vídeo (MSI)

    private static string MsiKey(string pnpId) =>
        $@"SYSTEM\CurrentControlSet\Enum\{pnpId}\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";

    /// <summary>
    /// Resultado de PciKeys por consulta: o WMI leva 100–300 ms e era refeito a cada leitura dos ajustes MSI (e na abertura,
    /// na thread da janela). Os dispositivos PCI só mudam quando o Windows avisa (WM_DEVICECHANGE → InvalidateDeviceCache).
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<List<string>>> PciCache = new();

    /// <summary>Dispositivo entrou ou saiu: a próxima leitura dos ajustes MSI consulta o WMI de novo.</summary>
    public static void InvalidateDeviceCache() => PciCache.Clear();

    /// <summary>Começa as consultas do WMI dos ajustes MSI em segundo plano, enquanto a janela é montada.</summary>
    public static void PrewarmDeviceKeys() => Task.Run(() => { GpuMsiKeys(); IoMsiKeys(); });

    /// <summary>Dispositivos PCI de uma classe do WMI (só PCI: USB e outros barramentos não têm modo MSI).</summary>
    private static List<string> PciKeys(string wql, string? vendorRegex = null)
    {
        string key = wql + "|" + vendorRegex;
        var lazy = PciCache.GetOrAdd(key, _ => new Lazy<List<string>>(() => QueryPciKeys(wql, vendorRegex)));
        var list = lazy.Value;
        if (list.Count == 0) PciCache.TryRemove(new KeyValuePair<string, Lazy<List<string>>>(key, lazy)); // falha ou nada: tenta de novo na próxima
        return new List<string>(list); // cópia: quem chama pode mexer na lista
    }

    private static List<string> QueryPciKeys(string wql, string? vendorRegex)
    {
        var list = new List<string>();
        foreach (string id in Infrastructure.Wmi.Query("windowstweaks", wql, o => o.RawStr("PNPDeviceID") ?? ""))
        {
            if (!id.StartsWith(@"PCI\VEN_", StringComparison.OrdinalIgnoreCase)) continue;
            if (vendorRegex != null && !System.Text.RegularExpressions.Regex.IsMatch(id, vendorRegex, System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;
            string k = MsiKey(id);
            if (!list.Contains(k)) list.Add(k);
        }
        return list;
    }

    /// <summary>Placas de vídeo PCI (NVIDIA, AMD, Intel) e o caminho da chave de interrupções de cada uma.</summary>
    private static List<string> GpuMsiKeys() =>
        PciKeys("SELECT PNPDeviceID FROM Win32_VideoController", @"^PCI\\VEN_(10DE|1002|8086)&");

    /// <summary>Placas de rede físicas (com cabo e Wi-Fi) e controladoras USB, os outros dois caminhos do input lag.</summary>
    private static List<string> IoMsiKeys() =>
        PciKeys("SELECT PNPDeviceID FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE")
            .Concat(PciKeys("SELECT PNPDeviceID FROM Win32_USBController")).Distinct().ToList();

    /// <summary>
    /// Modo MSI (o que o "MSI Utility" faz): o dispositivo avisa a CPU por mensagem em vez de por linha de interrupção
    /// compartilhada. Menos latência de DPC e menos engasgos. Os drivers recentes costumam já vir assim; quando não vêm,
    /// isso liga. O valor de antes de cada dispositivo fica guardado.
    /// </summary>
    private static Tweak MsiTweak(string id, string title, string desc, string effect, Func<List<string>> keys, int weight) => new()
    {
        Id = id, Weight = weight, NeedsRestart = true, Available = () => keys().Count > 0,
        Title = title, Description = desc, Effect = effect,
        Read = () => keys() is { Count: > 0 } ks && ks.All(k => ReadDword(Registry.LocalMachine, k, "MSISupported") == 1),
        Write = (on, s) =>
        {
            foreach (var k in keys())
            {
                if (on && ReadDword(Registry.LocalMachine, k, "MSISupported") == 1) continue;
                int lastSlash = k.LastIndexOf('\\');
                if (lastSlash > 0)
                {
                    using var parent = Registry.LocalMachine.OpenSubKey(k[..lastSlash], writable: false);
                    if (parent == null) continue;
                }
                string bk = $"{id}.{k}";
                if (!s.TweakBackup.ContainsKey(bk)) { s.TweakBackup[bk] = ReadDword(Registry.LocalMachine, k, "MSISupported")?.ToString() ?? "<ausente>"; s.Save(); }
                using var key = Registry.LocalMachine.CreateSubKey(k);
                if (on) key.SetValue("MSISupported", 1, RegistryValueKind.DWord);
                else if (s.TweakBackup[bk] is string prev && int.TryParse(prev, out int pv)) key.SetValue("MSISupported", pv, RegistryValueKind.DWord);
                else key.DeleteValue("MSISupported", false);
            }
        },
        Restore = s =>
        {
            var missing = 0;
            foreach (var (bk, prev) in s.TweakBackup.Where(kv => kv.Key.StartsWith(id + ".")).ToList())
            {
                string path = bk[(id.Length + 1)..];
                // O caminho vem da cópia: só chaves de interrupção de dispositivos PCI.
                if (!path.StartsWith(@"SYSTEM\CurrentControlSet\Enum\PCI\", StringComparison.OrdinalIgnoreCase)
                    || !path.EndsWith("MessageSignaledInterruptProperties", StringComparison.OrdinalIgnoreCase)) continue;
                using var key = Registry.LocalMachine.OpenSubKey(path, writable: true);
                if (key == null) { missing++; continue; }
                if (int.TryParse(prev, out int pv)) key.SetValue("MSISupported", pv, RegistryValueKind.DWord);
                else key.DeleteValue("MSISupported", false);
            }
            if (missing > 0)
                throw new InvalidOperationException($"{missing} dispositivo(s) PCI ausente(s) ou sem acesso ao registro.");
        },
        VerifyRestoredKeys = s =>
        {
            var ok = new List<string>();
            foreach (var (bk, prev) in s.TweakBackup.Where(kv => kv.Key.StartsWith(id + ".")).ToList())
            {
                string path = bk[(id.Length + 1)..];
                if (!path.StartsWith(@"SYSTEM\CurrentControlSet\Enum\PCI\", StringComparison.OrdinalIgnoreCase)
                    || !path.EndsWith("MessageSignaledInterruptProperties", StringComparison.OrdinalIgnoreCase)) continue;
                using var key = Registry.LocalMachine.OpenSubKey(path, writable: false);
                if (key == null) continue;
                string cur = key.GetValue("MSISupported") is int v ? v.ToString() : "<ausente>";
                if (cur == prev) ok.Add(bk);
            }
            return ok;
        },
    };

    private static Tweak GpuMsiTweak() => MsiTweak("gpumsi", "Placa de vídeo em modo MSI (interrupções por mensagem)",
        "Configura a placa de vídeo para usar interrupções por mensagem (MSI) em vez de linha compartilhada no registro do dispositivo.",
        "Muitos drivers já vêm com MSI ativo (nesse caso aparece como aplicado). O ganho em latência DPC ou FPS não é demonstrado sem medição neste PC; fica opcional até validação.",
        GpuMsiKeys, weight: 0);

    private static Tweak IoMsiTweak() => MsiTweak("iomsi", "Rede e USB em modo MSI",
        "Liga o modo MSI nas placas de rede (cabo e Wi-Fi) e nas controladoras USB, onde ficam mouse, teclado e headset.",
        "Menos latência de interrupção no caminho do mouse e da rede. Confira com o Teste de engasgos antes e depois. " +
        "Se algum dispositivo parar depois de reiniciar (raro, em placas antigas), desligue aqui e reinicie.",
        IoMsiKeys, weight: 0);

    private static void ApplyMouse(string[] v)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(@"Control Panel\Mouse"))
        {
            k.SetValue("MouseSpeed", v[0]);
            k.SetValue("MouseThreshold1", v[1]);
            k.SetValue("MouseThreshold2", v[2]);
        }
        // Aplica na hora, sem precisar sair da conta.
        var p = v.Select(int.Parse).ToArray();
        SystemParametersInfo(0x0004 /* SPI_SETMOUSE */, 0, p, 0x01 | 0x02);
    }

    // ------------------------------------------------------------------ plano de energia

    /// <summary>Só GUIDs (ou o apelido scheme_current) vão para o powercfg: os valores salvos vêm de um arquivo.</summary>
    private static string? SafeGuid(string? s) =>
        s == "scheme_current" ? s : Guid.TryParse(s, out var g) ? g.ToString() : null;

    private static string? ActiveScheme()
    {
        if (Infrastructure.PowerApi.ActiveScheme() is string native) return native;
        var m = System.Text.RegularExpressions.Regex.Match(PowerCfg("/getactivescheme"), @"[0-9a-fA-F\-]{36}");
        return m.Success ? m.Value.ToLowerInvariant() : null;
    }

    private static string PowerCfg(string args) => Infrastructure.ProcessRunner.Run("powercfg.exe", args);

    private static void PowerCfgChecked(string args)
    {
        var (code, output) = SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("powercfg.exe"), args, 10_000);
        if (code != 0) throw new InvalidOperationException($"powercfg {args} falhou ({code}): {output}".Trim());
    }

    [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, int[] data, uint winIni);
}
