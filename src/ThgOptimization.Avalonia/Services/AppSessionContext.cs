using ThgOptimization.Infrastructure.Intelligence;

namespace ThgOptimization.Services;

/// <summary>Estado compartilhado e serviços vivos entregues às 7 páginas carregadas sob demanda.</summary>
public sealed class AppSessionContext
{
    private readonly List<Tweak> _descriptorTweaks;
    private readonly object _tweakCatalogLock = new();
    private List<Tweak> _tweaks;
    private volatile bool _tweaksReady;
    private Task? _tweakCatalogTask;
    private int _tweakCatalogGeneration;

    public AppSessionContext()
    {
        // Descritores puros de imediato; a disponibilidade (WMI de PCI) é resolvida em segundo plano por EnsureTweaksReadyAsync.
        _descriptorTweaks = WindowsTweaks.Descriptors();
        _tweaks = _descriptorTweaks.Where(t => !t.DeferredAvailability && WindowsTweaks.IsAvailable(t)).ToList();
    }

    public required AppSettings Settings { get; init; }
    public required SensorMonitor Monitor { get; init; }
    public required FrameMonitor Frames { get; init; }
    /// <summary>Acesso ao registro/tarefa de "Iniciar com o Windows"; os testes injetam um falso.</summary>
    public IStartWithWindowsBackend StartWithWindowsBackend { get; init; } = WindowsStartupBackend.Instance;
    /// <summary>Executável desta instalação, gravado no valor Run ao ligar "Iniciar com o Windows".</summary>
    public string AppExePath { get; init; } = Environment.ProcessPath ?? "";
    /// <summary>Avisa a bandeja quando a tela de Configurações muda "Iniciar com o Windows".</summary>
    public Action<bool>? StartWithWindowsChanged { get; init; }
    /// <summary>Acesso à tarefa agendada do agente para "Iniciar o agente com o Windows"; os testes injetam um falso.</summary>
    public IAgentWithWindowsBackend AgentWithWindowsBackend { get; init; } = WindowsAgentWithWindowsBackend.Instance;
    /// <summary>O agente está respondendo? Usado para mostrar "Sair e parar o agente" só quando ele está ativo.</summary>
    public Func<bool> AgentActive { get; init; } = static () => Infrastructure.AgentClient.IsPipePresent();
    /// <summary>Pede ao agente que encerre pelo IPC já existente ("shutdown").</summary>
    public Func<Task<bool>> StopAgentAsync { get; init; } = static async () =>
        (await Infrastructure.AgentClient.ShutdownAsync(timeoutMs: 1000).ConfigureAwait(false))?.Ok == true;
    public RgbEngine? Rgb { get; set; }
    /// <summary>Curvas de fan: vivem o app inteiro (seguem valendo com a janela na bandeja).</summary>
    public FanService? Fans { get; set; }
    /// <summary>Telas LCD: a atualização contínua segue com a janela na bandeja.</summary>
    public LcdService? Lcd { get; set; }
    public GameModeEngine? GameMode { get; set; }
    public IntelligenceService? Intelligence { get; set; }
    public List<GpuInfo> Gpus { get; set; } = new();
    public List<InfoNode> SystemInfo { get; set; } = new();
    public string CpuName { get; set; } = "";
    /// <summary>Catálogo publicado: a referência é trocada inteira, nunca alterada depois de publicada.</summary>
    public IReadOnlyList<Tweak> Tweaks => Volatile.Read(ref _tweaks);
    /// <summary>O catálogo já teve a disponibilidade resolvida (os ajustes de PCI/MSI entraram ou saíram).</summary>
    public bool TweaksReady => _tweaksReady;
    public event Action? TweaksChanged;
    internal Func<IReadOnlyList<Tweak>, Task<List<Tweak>>>? TweakAvailabilityResolver { get; init; }

    /// <summary>Resolve a disponibilidade uma única vez, em segundo plano, e atualiza <see cref="Tweaks"/> ao terminar.</summary>
    public Task EnsureTweaksReadyAsync() => _tweakCatalogTask ??= StartTweakCatalogLoad();

    /// <summary>
    /// Dispositivo entrou ou saiu: invalida o cache PCI e reconsulta a disponibilidade em segundo plano. Só a geração
    /// mais nova é publicada; respostas atrasadas de consultas anteriores são descartadas. Os backups em
    /// <see cref="AppSettings.TweakBackup"/> não são alterados.
    /// </summary>
    internal Task RefreshTweaksOnDevicesChangedAsync()
    {
        WindowsTweaks.InvalidateDeviceCache();
        return StartTweakCatalogLoad();
    }

    private Task StartTweakCatalogLoad()
    {
        int generation;
        lock (_tweakCatalogLock) generation = ++_tweakCatalogGeneration;
        return LoadTweakCatalogAsync(generation);
    }

    private async Task LoadTweakCatalogAsync(int generation)
    {
        List<Tweak> available;
        try
        {
            var resolver = TweakAvailabilityResolver ?? (descriptors => WindowsTweaks.ResolveAvailableAsync(descriptors));
            available = await resolver(_descriptorTweaks);
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Warn("tweaks", ex);
            available = _descriptorTweaks.Where(t => !t.DeferredAvailability && WindowsTweaks.IsAvailable(t)).ToList();
        }
        lock (_tweakCatalogLock)
        {
            if (generation != _tweakCatalogGeneration) return;
            Volatile.Write(ref _tweaks, available);
            _tweaksReady = true;
        }
        TweaksChanged?.Invoke();
    }
    public LatencyResult? LastLatency { get; set; }
    public UpdateInfo? AvailableUpdate { get; set; }
    public bool BoostActive => Settings.AutoGameMode;
    public bool OverlayActive { get; set; }
    /// <summary>Último resultado de reversão do GAME BOOST, para a Central e resumos exibirem pendências.</summary>
    internal Core.Performance.BoostRevertResult? LastBoostRevert { get; set; }
    /// <summary>Última medição PresentMon (botão da página Jogos ou atalho global).</summary>
    public Core.Benchmark.PresentMonSummary? LastCapture { get; set; }

    // Atalhos globais: quem registra é a janela principal (dona do HWND).
    public Func<HotkeyAction, bool> HotkeyActive { get; init; } = _ => false;
    public Func<HotkeyAction, uint, uint, string?> TryRebindHotkey { get; init; } = (_, _, _) => "Atalhos indisponíveis.";
    public Action<HotkeyAction> ResetHotkey { get; init; } = _ => { };
    public Action<HotkeyAction> DisableHotkey { get; init; } = _ => { };
    /// <summary>Solta os atalhos enquanto a tela grava um novo (senão a combinação vai para o WM_HOTKEY e não chega à tela).</summary>
    public Action<bool> SuspendHotkeys { get; init; } = _ => { };
    public bool CapturingHotkey { get; set; }

    public event Action? DevicesChanged;
    internal void NotifyDevicesChanged()
    {
        DevicesChanged?.Invoke();
        _ = RefreshTweaksOnDevicesChangedAsync();
    }

    public bool HardwareReady { get; private set; }
    public event Action? HardwareReadyChanged;
    internal void NotifyHardwareReady()
    {
        HardwareReady = true;
        HardwareReadyChanged?.Invoke();
    }

    internal Func<List<GpuInfo>>? CollectGpus { get; init; }
    internal TimeProvider TimeProvider { get; init; } = TimeProvider.System;
    internal Func<AppSessionContext, GpuInfo?, ViewModels.StressSensors, ViewModels.OcServices>? OcServicesFactory { get; init; }

    private int _activeStressCount;
    public bool StressActive => Volatile.Read(ref _activeStressCount) > 0;
    internal void SetStressActive(bool active)
    {
        if (active) Interlocked.Increment(ref _activeStressCount);
        else
        {
            int after = Interlocked.Decrement(ref _activeStressCount);
            if (after < 0) Interlocked.Exchange(ref _activeStressCount, 0);
        }
    }

    public required Func<string, string, string, string?, Task<bool>> ConfirmAsync { get; init; }
    public required Func<string, string, Task> InfoAsync { get; init; }
    public required Action<string, string> Toast { get; init; }
    public required Action<string> NavigateTo { get; init; }
    public required Action RefreshDashboard { get; init; }
    public required Func<Task> CheckUpdateManualAsync { get; init; }
    /// <summary>Aviso da página Configurações quando o canal beta muda: a janela descarta a oferta guardada.</summary>
    public Action UpdateChannelChanged { get; init; } = () => { };
    public required Action ToggleOverlay { get; init; }
    public required Func<Task> ToggleBoostAsync { get; init; }
}
