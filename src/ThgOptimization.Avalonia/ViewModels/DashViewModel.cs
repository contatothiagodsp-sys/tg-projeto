using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.ViewModels;

/// <summary>Leitura instantânea de sensores, memória, FPS e hardware exibida no painel.</summary>
public sealed record DashTelemetry(
    float? CpuLoad,
    float? CpuTemp,
    float? CpuClockMhz,
    float? GpuLoad,
    float? GpuTemp,
    float? GpuPowerW,
    NativeSystemInfo.MemoryStatus? Memory,
    FrameStats? Fps,
    bool OverlayActive,
    string CpuName,
    string? PrimaryGpuName);

/// <summary>Dependências externas da página Visão Geral. Os testes substituem tudo por implementações falsas.</summary>
public sealed record DashServices(
    Func<bool> BoostActive,
    Func<string?> ActiveGame,
    Func<Task> ToggleBoost,
    Func<Task<AgentResponse?>> PurgeAgentRam,
    Func<(bool Ok, long FreedBytes, string? Error)> PurgeLocalRam,
    Action<string, string> Toast,
    Action ToggleOverlay,
    Action<string> NavigateTo,
    Func<CryptoVault.VaultHealth> InspectVault,
    Func<DashTelemetry> ReadTelemetry,
    Func<Task<AgentResponse?>> GetAgentStatus);

/// <summary>
/// Painel principal (Visão Geral): estado do cofre, status do agente auxiliar, GAME BOOST, cartões de telemetria
/// ao vivo e atalhos rápidos. Os gráficos sparkline continuam no code-behind. Sem Avalonia: roda nos testes.
/// </summary>
public sealed partial class DashViewModel : ObservableObject
{
    private readonly DashServices _svc;
    private DateTime? _lastAgentCheck;
    private int _checkingAgent;

    public DashViewModel(DashServices services) => _svc = services;

    // ---- Cabeçalho e pílulas de status ----
    [ObservableProperty] private string _subtitle = "Monitoramento do PC e otimização para jogos em um clique";

    [ObservableProperty] private string _vaultText = "Cofre protegido";
    [ObservableProperty] private bool _vaultOk = true;
    [ObservableProperty] private bool _vaultWarn;
    [ObservableProperty] private string _vaultTip = "";

    [ObservableProperty] private string _agentText = "Agente verificando…";
    [ObservableProperty] private bool _agentOk;
    [ObservableProperty] private string _agentTip = "";

    // ---- Hero GAME BOOST ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BoostStateText), nameof(BoostButtonText), nameof(ActiveGameText))]
    private bool _boostOn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveGameText))]
    private string? _activeGame;

    [ObservableProperty] private bool _togglingBoost;

    public string BoostStateText => BoostOn ? "ATIVO" : "DESLIGADO";
    public string BoostButtonText => BoostOn ? "DESLIGAR GAME BOOST" : "ATIVAR GAME BOOST";
    public string ActiveGameText => ActiveGame is { Length: > 0 } gn
        ? $"Jogo ativo: {gn} (modo leve e otimizações aplicadas)"
        : BoostOn
            ? "GAME BOOST ativo · aguardando abertura de jogo"
            : "Nenhum jogo em foco no momento";

    // ---- Cartões de telemetria ----
    [ObservableProperty] private string _cpuLoadText = "— %";
    [ObservableProperty] private string _cpuDetailText = "— °C · — MHz";
    [ObservableProperty] private string _gpuLoadText = "— %";
    [ObservableProperty] private string _gpuDetailText = "— °C · — W";
    [ObservableProperty] private string _ramUsedText = "— GB";
    [ObservableProperty] private string _ramDetailText = "— livre";
    [ObservableProperty] private string _fpsText = "—";
    [ObservableProperty] private string _fpsDetailText = "1% low —";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverlayButtonText))]
    private bool _overlayOn;

    public string OverlayButtonText => OverlayOn ? "Desligar Overlay" : "Ligar Overlay";

    /// <summary>Atualiza os indicadores do cofre criptográfico sem descriptografar os dados.</summary>
    public void RefreshVault()
    {
        try
        {
            var health = _svc.InspectVault();
            if (health.PlaintextFiles == 0)
            {
                VaultText = $"Cofre seguro ({health.EncryptedFiles})";
                VaultOk = true;
                VaultWarn = false;
            }
            else
            {
                VaultText = $"Cofre: {health.PlaintextFiles} pendente(s)";
                VaultOk = false;
                VaultWarn = true;
            }
            VaultTip = $"{health.CipherSuite} · Cifrados: {health.EncryptedFiles} · Texto claro: {health.PlaintextFiles}";
        }
        catch (UnauthorizedAccessException)
        {
            VaultText = "Cofre protegido";
            VaultOk = true;
            VaultWarn = false;
            VaultTip = "Criptografia AES-256-GCM + HKDF-SHA256 + DPAPI";
        }
        catch (Exception ex)
        {
            AppLog.Warn("cofre", ex);
        }
    }

    /// <summary>Consulta o estado do agente auxiliar evitando chamadas sobrepostas.</summary>
    public async Task RefreshAgentStatusAsync()
    {
        if (Interlocked.Exchange(ref _checkingAgent, 1) != 0) return;
        try
        {
            var resp = await _svc.GetAgentStatus();
            if (resp is { Ok: true, Status: { } st })
            {
                AgentText = $"Agente ativo ({st.PrivateMb} MB)";
                AgentOk = true;
                AgentTip = $"ThgAgent PID {st.Pid} · v{st.Version} · {st.PrivateMb} MB privados";
            }
            else
            {
                AgentText = "Modo integrado";
                AgentOk = false;
                AgentTip = "Executando em modo portátil sem agente auxiliar separado";
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("agente", ex);
        }
        finally
        {
            Volatile.Write(ref _checkingAgent, 0);
        }
    }

    /// <summary>Sincroniza o estado atual do GAME BOOST e do jogo em foco.</summary>
    public void RefreshBoost()
    {
        BoostOn = _svc.BoostActive();
        ActiveGame = _svc.ActiveGame();
    }

    /// <summary>Atualiza todos os cartões de telemetria e devolve os percentuais para os gráficos sparkline.</summary>
    public (double? CpuLoad, double? GpuLoad, double? RamPct) Tick(DateTime utcNow)
    {
        RefreshBoost();

        var t = _svc.ReadTelemetry();

        CpuLoadText = t.CpuLoad is float cl ? $"{cl:0} %" : "— %";
        CpuDetailText = $"{(t.CpuTemp is float ct ? $"{ct:0.#} °C" : "— °C")} · {(t.CpuClockMhz is float cc ? $"{cc:0} MHz" : "— MHz")}";
        double? cpuLoad = t.CpuLoad is float cVal ? cVal : null;

        GpuLoadText = t.GpuLoad is float gl ? $"{gl:0} %" : "— %";
        GpuDetailText = $"{(t.GpuTemp is float gt ? $"{gt:0.#} °C" : "— °C")} · {(t.GpuPowerW is float gp ? $"{gp:0.#} W" : "— W")}";
        double? gpuLoad = t.GpuLoad is float gVal ? gVal : null;

        double? ramPct = null;
        if (t.Memory is { } ms)
        {
            double totalGb = ms.TotalPhys / 1073741824.0;
            double availGb = ms.AvailPhys / 1073741824.0;
            double usedGb = Math.Max(0, totalGb - availGb);
            double pct = totalGb > 0 ? 100.0 * usedGb / totalGb : 0;
            RamUsedText = $"{usedGb:0.0} GB";
            RamDetailText = $"{availGb:0.0} GB livre de {totalGb:0.0} GB ({pct:0}%)";
            ramPct = pct;
        }
        else
        {
            RamUsedText = "— GB";
            RamDetailText = "— livre";
        }

        OverlayOn = t.OverlayActive;
        if (t.Fps is { Fps: > 0 } fps)
        {
            FpsText = $"{fps.Fps:0} FPS";
            FpsDetailText = $"1% low {fps.Low1Fps:0} · {fps.FrameTimeMs:0.0} ms";
        }
        else
        {
            FpsText = "—";
            FpsDetailText = t.OverlayActive ? "Overlay ativo (aguardando jogo)" : "Overlay desligado";
        }

        if (!string.IsNullOrWhiteSpace(t.CpuName))
            Subtitle = !string.IsNullOrWhiteSpace(t.PrimaryGpuName) ? $"{t.CpuName} · {t.PrimaryGpuName}" : t.CpuName;

        if (_lastAgentCheck is null || (utcNow - _lastAgentCheck.Value).TotalSeconds >= 10)
        {
            _lastAgentCheck = utcNow;
            _ = RefreshAgentStatusAsync();
        }

        return (cpuLoad, gpuLoad, ramPct);
    }

    // ---- Comandos ----
    [RelayCommand]
    private async Task ToggleBoost()
    {
        if (TogglingBoost) return;
        TogglingBoost = true;
        try
        {
            await _svc.ToggleBoost();
        }
        catch (Exception ex)
        {
            AppLog.Warn("boost", ex);
        }
        finally
        {
            TogglingBoost = false;
            RefreshBoost();
        }
    }

    [RelayCommand]
    private async Task PurgeRam()
    {
        try
        {
            await Task.Run(async () =>
            {
                var agent = await _svc.PurgeAgentRam().ConfigureAwait(false);
                if (agent is { Ok: true })
                {
                    _svc.Toast("Memória RAM", $"Memória em espera limpa pelo agente: {agent.FreedBytes / 1048576.0:N0} MB liberados.");
                    return;
                }
                var (ok, freed, err) = _svc.PurgeLocalRam();
                _svc.Toast("Memória RAM", ok ? $"Memória limpa: {freed / 1048576.0:N0} MB liberados." : $"Não foi possível limpar: {err}");
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("ram", ex);
            _svc.Toast("Memória RAM", $"Não foi possível limpar: {FriendlyError.Of(ex)}");
        }
    }

    [RelayCommand]
    private void ToggleOverlay()
    {
        _svc.ToggleOverlay();
        OverlayOn = !OverlayOn;
    }

    [RelayCommand]
    private void Navigate(string? target)
    {
        if (!string.IsNullOrEmpty(target)) _svc.NavigateTo(target);
    }
}
