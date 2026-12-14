#pragma warning disable THGOC001 // provedores de offset: a trava OcGate continua decidindo se algo chega ao hardware
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Oc;

namespace ThgOptimization.ViewModels;

/// <summary>O que a aba Overclock usa do sistema. Os testes trocam cada peça.</summary>
public sealed record OcServices(
    Func<IGpuTuningInfo?> Nvidia,
    Func<IOverclockProvider?> OffsetProvider,
    string GpuName,
    string GpuVendor,
    string CpuName,
    Func<string, string, string, string?, Task<bool>> Confirm,
    Func<bool> IsAdmin,
    Action ArmWatchdog,
    Action DisarmWatchdog,
    Func<HardwareErrors> RecentErrors,
    Func<(string Maker, string Model)> Motherboard,
    Func<OcBackends> Backends,
    Func<GpuWorkerRequest, GpuWorkerClient> GpuWorker,
    Func<(Func<int>? Count, IDisposable? Handle)> Whea,
    StressSensors Sensors,
    Func<StressTester> NewStress,
    Action<bool> SetGpuBeta,
    TimeProvider? TimeProvider = null,
    Action<bool>? SetStressActive = null,
    Func<string?>? CurrentHardwareToken = null);

/// <summary>
/// Aba Overclock: limite de energia e teto de clock da GPU NVIDIA (NVML, tudo ou nada, volta ao padrão ao reiniciar), com aviso de
/// risco, confirmação em 20 s ("manter este ajuste?"), perfis, verificador de estabilidade (stress de CPU/RAM/GPU que desfaz o ajuste
/// de GPU se algo falhar), teste da memória de vídeo, offset de clock (NVIDIA e AMD, atrás da trava OcGate), erros recentes e o guia
/// da BIOS. Sem nada de Avalonia: roda nos testes.
/// </summary>
public partial class OcViewModel : ObservableObject, IDisposable
{
    public static readonly string[] TargetLabels = { "CPU + RAM", "GPU", "CPU + RAM + GPU" };
    public static readonly TimeSpan[] Durations = { TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30) };
    public static readonly string[] DurationLabels = { "5 min", "15 min", "30 min" };
    public static readonly TimeSpan[] VramDurations = { TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30) };
    public static readonly string[] VramDurationLabels = { "Rápido · 2 min", "Padrão · 10 min", "Longo · 30 min" };
    public const int KeepSeconds = 20, ProfileSlots = 5;

    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly OcServices _svc;
    private readonly IGpuTuningInfo? _gpu;
    private readonly TimeProvider _time;
    private readonly OcConfirmationSession _confirmSession;
    private readonly string? _capturedHardwareToken;
    private readonly object _verifyGate = new();
    private readonly object _vramGate = new();
    private List<(string Label, uint? Cap)> _caps = new();
    private uint? _currentCap;
    private StressTester? _stress;
    private IDisposable? _wheaHandle;
    private TaskCompletionSource? _verifyFinishTcs;
    private bool _verifying, _verifyStoppedByUser, _verifyReportedActive, _verifyTestedGpu;
    private string _verifyLabel = "";
    private GpuWorkerClient? _vram;
    private ITimer? _vramTimer;
    private DateTime _vramUntil;
    private IOverclockProvider? _offset;
    private OcRollbackWatchdog? _offsetWatch;
    private IDisposable? _offsetWhea;
    private GpuOcOutcome? _lastRevertOutcome;
    private GpuManagedAdjustment? _managedGpu;
    private GpuManagedAdjustment? _managedGpuBeforePending;

    /// <summary>Só nos testes: relógio controlado.</summary>
    internal Func<DateTime> Now { get; init; }
    /// <summary>Só nos testes: a conferência do clock não espera.</summary>
    internal Action<TimeSpan>? Wait { get; init; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PowerText))] private double _powerW;
    [ObservableProperty] private double _powerMinW;
    [ObservableProperty] private double _powerMaxW = 1;
    [ObservableProperty] private int _capIndex;
    [ObservableProperty] private string[] _capLabels = Array.Empty<string>();
    [ObservableProperty] private string _gpuState = "";
    [ObservableProperty] private string _resultText = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle))] private bool _busy;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(KeepVisible))] private int _keepCountdown;
    [ObservableProperty] private string _profilesText = "";
    [ObservableProperty] private bool _autoProfile;

    [ObservableProperty] private int _targetIndex = 2;
    [ObservableProperty] private int _durationIndex = 1;
    [ObservableProperty] private string _label = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle), nameof(VerifyButtonText))] private bool _verifyRunning;
    [ObservableProperty] private string _verifyStatus = "";
    [ObservableProperty] private string _verdictText = "";
    [ObservableProperty] private string _historyText = "";

    [ObservableProperty] private int _vramDurationIndex = 1;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle), nameof(VramButtonText))] private bool _vramRunning;
    [ObservableProperty] private string _vramText = "Grava e confere até 70% da memória da placa de vídeo, em passadas com padrões diferentes. Um erro já reprova.";

    [ObservableProperty] private int _offsetMhz;
    [ObservableProperty] private string _offsetText = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(OffsetConfirmVisible))] private bool _offsetPending;

    [ObservableProperty] private string _errorsText = "Lendo o registro de eventos…";
    [ObservableProperty] private string _setupText = "";
    [ObservableProperty] private string _guideText = "";

    public bool HasNvidia => _gpu != null;
    public bool HasOffset => _offset != null;
    public bool Idle => !Busy && !VerifyRunning && !VramRunning;
    public bool HasPendingRevert => _confirmSession.HasPending;
    public bool KeepVisible => KeepCountdown > 0 || HasPendingRevert;
    internal Task PendingRevertTask => _confirmSession.PendingRevertTask;
    public bool OffsetConfirmVisible => OffsetPending;
    public string PowerText => $"{PowerW:0} W";
    public string VerifyButtonText => VerifyRunning ? "Cancelar verificação" : "Iniciar verificação";
    public string VramButtonText => VramRunning ? "Parar teste de VRAM" : "Testar a memória de vídeo";
    public string GpuTitle => "GPU · " + (_svc.GpuName.Length > 0 ? _svc.GpuName : "não encontrada");
    public string OffsetLimits => _offset?.Vendor == OcVendor.AmdGpu
        ? $"0 a +{OcLimits.AmdGpuMaxSafeOcMhz} MHz (até +{OcLimits.AmdGpuMaxOffsetMhz} com confirmação), abaixo de {OcLimits.AmdGpuMaxTempC:0} °C"
        : $"0 a +{OcLimits.NvidiaMaxOffsetMhz} MHz, abaixo de {OcLimits.NvidiaMaxTempC:0} °C";
    public string GateText => OffsetBeta
        ? "Beta ligado: o offset grava de verdade. Suba em passos pequenos (+30, +50, +75), rode o verificador a cada passo e confirme. Erro de hardware, queda do driver ou temperatura no limite desfazem sozinhos."
        : "Travado: ainda não foi testado em hardware real. Falta: " + string.Join(" ", OcGate.PendingCriteria.Take(2).Select((c, i) => $"({i + 1}) {c}")) +
          " Ligue o beta para testar por sua conta.";
    public string OffsetBetaButtonText => OffsetBeta ? "Desligar o beta do offset" : "Ligar o beta do offset";

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(GateText), nameof(OffsetBetaButtonText))] private bool _offsetBeta;

    /// <summary>
    /// Liga ou desliga o beta. Ligar pede um aviso próprio, além do aceite de risco. Desligar primeiro desfaz o offset aplicado,
    /// porque com a trava fechada o provedor não grava mais nada, nem a volta.
    /// </summary>
    [RelayCommand]
    private async Task ToggleOffsetBeta()
    {
        if (_offset == null || !Idle) return;
        if (OffsetBeta)
        {
            if (_offsetWatch != null) await _offsetWatch.StopBackgroundMonitorAsync();
            var r = await Task.Run(_offset.Restore);
            if (!r.Ok)
            {
                OffsetText = "O beta continua ligado: não foi possível desfazer o offset antes de travar. " + r.Message;
                return;
            }
            SetOffsetBeta(false);
            OffsetPending = false;
            OffsetText = GateText;
            return;
        }
        if (!await ConfirmRiskAsync()) return;
        if (!await _svc.Confirm("Beta do offset de clock",
                "Este ajuste ainda não foi testado em placas reais pelo tHg. Ele grava no driver de vídeo e, na AMD, pode continuar valendo até você desfazer ou reiniciar o driver. " +
                "Se o app fechar com o offset aplicado, desfaça pelo software do fabricante (Adrenalin ou NVIDIA App). Ligar mesmo assim?",
                "Ligar o beta", "Cancelar"))
            return;
        SetOffsetBeta(true);
        OffsetText = GateText;
    }

    private void SetOffsetBeta(bool on)
    {
        _settings.Mutate(() => _settings.OcGpuOffsetBeta = on);
        _save();
        _svc.SetGpuBeta(on);
        OffsetBeta = on;
    }

    public OcViewModel(AppSettings settings, Action save, OcServices services)
    {
        _settings = settings;
        _save = save;
        _svc = services;
        _time = services.TimeProvider ?? TimeProvider.System;
        Now = () => _time.GetLocalNow().DateTime;
        _confirmSession = new OcConfirmationSession(
            _time,
            RevertPendingCoreAsync,
            left => KeepCountdown = left,
            () => ResultText = "Sem confirmação: voltando ao ajuste anterior…",
            () =>
            {
                OnPropertyChanged(nameof(HasPendingRevert));
                OnPropertyChanged(nameof(KeepVisible));
            });
        _gpu = Safe(services.Nvidia);
        _offset = Safe(services.OffsetProvider);
        _capturedHardwareToken = SafeHardwareToken();
        _currentCap = OcClockState.RestoredCap(settings.OcAppliedCapMhz, settings.OcAppliedCapAtUtc, BootTimeUtc());
        if (_gpu != null && _currentCap != null && string.Equals(settings.OcRiskHardwareId, HardwareId, StringComparison.Ordinal))
            _managedGpu = new GpuManagedAdjustment(HardwareId, null, _currentCap);
        _autoProfile = settings.OcAutoProfile >= 0;
        _offsetBeta = settings.OcGpuOffsetBeta;
        services.SetGpuBeta(_offsetBeta);
        LoadGpu();
        RefreshProfiles();
        RefreshHistory();
        SetupText = "CPU · " + OcSetupAdvisor.CpuAdvice(services.CpuName) + "\nGPU · " + OcSetupAdvisor.GpuAdvice(services.GpuName);
        OffsetText = HasOffset ? GateText : "Offset de clock só em placas NVIDIA (NVML) e AMD (ADLX) com o driver do fabricante.";
    }

    private static T? Safe<T>(Func<T?> f) where T : class
    {
        try { return f(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or System.Runtime.InteropServices.SEHException)
        {
            Infrastructure.AppLog.Warn("oc", ex);
            return null;
        }
    }

    private static DateTime BootTimeUtc() => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>Leituras lentas (registro de eventos, WMI, drivers): chame fora do construtor, em segundo plano.</summary>
    public async Task LoadSlowAsync()
    {
        try
        {
            var errors = await Task.Run(_svc.RecentErrors);
            ErrorsText = errors.Error != null ? "Não foi possível ler o registro: " + errors.Error
                : errors.Total == 0 ? "Nenhum erro de hardware nem reinício do driver de vídeo nos últimos 7 dias."
                : $"Últimos 7 dias: {errors.Whea} erro(s) WHEA · {errors.GpuResets} reinício(s) do driver de vídeo.\nÚltimo: {errors.LastDetail}";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorsText = "Não foi possível ler o registro: " + ex.Message; }
        try
        {
            var (maker, model) = await Task.Run(_svc.Motherboard);
            GuideText = OcBiosGuide.Text(maker, model, _svc.CpuName);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { GuideText = OcBiosGuide.Text("", "", _svc.CpuName); Infrastructure.AppLog.Debug("oc", ex); }
        try
        {
            var b = await Task.Run(_svc.Backends);
            SetupText += "\nNeste PC: " + OcSetupAdvisor.BackendSummary(b);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Infrastructure.AppLog.Debug("oc", ex); }
    }

    // ------------------------------------------------------------ energia e teto (NVIDIA)

    private void LoadGpu()
    {
        if (_gpu == null)
        {
            GpuState = _svc.GpuName.Length > 0 ? OcSetupAdvisor.GpuAdvice(_svc.GpuName) : "Ajustes de energia e teto só em placas NVIDIA (NVML oficial).";
            return;
        }
        if (_gpu.PowerConstraintsMw() is { } c && c.Min > 0 && c.Max > c.Min)
        {
            PowerMinW = c.Min / 1000.0;
            PowerMaxW = c.Max / 1000.0;
        }
        if (_gpu.PowerLimitMw() is uint now) PowerW = Math.Clamp(now / 1000.0, PowerMinW, PowerMaxW);
        _caps = OcClockState.Choices(_gpu.MaxClockMhz(), _currentCap);
        CapLabels = _caps.Select(c => c.Label).ToArray();
        CapIndex = Math.Max(0, OcClockState.SelectedChip(_caps.Select(c => c.Cap).ToList(), _currentCap));
        UpdateState();
    }

    public void UpdateState()
    {
        if (_gpu == null) return;
        string W(uint? mw) => mw is uint v ? $"{v / 1000.0:0} W" : "—";
        GpuState = $"Limite de energia atual {W(_gpu.PowerLimitMw())} (padrão {W(_gpu.PowerDefaultMw())}, faixa {PowerMinW:0} a {PowerMaxW:0} W) · " +
                   $"teto de clock: {(_currentCap is uint c ? $"{c} MHz" : "nenhum")} · clock agora: {(_gpu.ClockMhz() is uint mhz ? $"{mhz} MHz" : "—")}" +
                   (_gpu.TempC() is double t ? $" · {t:0} °C" : "");
    }

    private string HardwareId => OcRisk.HardwareId(_svc.GpuVendor, _svc.GpuName);

    /// <summary>Primeira vez nesta placa: aviso de garantia. Placa trocada pede o aceite de novo.</summary>
    private async Task<bool> ConfirmRiskAsync()
    {
        string? migrated = OcRisk.MigratedId(_settings.OcRiskAccepted, _settings.OcRiskHardwareId, HardwareId);
        if (migrated != _settings.OcRiskHardwareId) { _settings.Mutate(() => _settings.OcRiskHardwareId = migrated); _save(); }
        if (OcRisk.IsAccepted(_settings.OcRiskAccepted, _settings.OcRiskHardwareId, HardwareId)) return true;
        bool ok = await _svc.Confirm("Antes de ajustar a placa de vídeo",
            "Mudar limites de energia e clocks pode causar instabilidade e perda de dados, e alguns fabricantes não cobrem danos por overclock na garantia. " +
            "Os ajustes voltam ao padrão ao reiniciar o PC e o tHg desfaz sozinho se você não confirmar em 20 segundos. Quer continuar, por sua conta e risco?",
            "Entendi, continuar", "Cancelar");
        if (!ok) return false;
        _settings.Mutate(() => { _settings.OcRiskAccepted = true; _settings.OcRiskHardwareId = HardwareId; });
        _save();
        return true;
    }

    [RelayCommand]
    private async Task Apply()
    {
        if (_gpu == null || Busy) return;
        if (!_svc.IsAdmin()) { ResultText = "Abra o tHg Optimization como administrador para mudar a placa de vídeo."; return; }
        if (!await ConfirmRiskAsync()) return;
        await ApplyAsync((uint)Math.Round(PowerW * 1000), _caps.ElementAtOrDefault(CapIndex).Cap, askToKeep: true);
    }

    /// <summary>Tudo ou nada (GpuOcTransaction). "Aplicado" só depois de ler de volta.</summary>
    private async Task<GpuOcOutcome> ApplyAsync(uint mw, uint? cap, bool askToKeep)
    {
        if (_gpu == null) return new GpuOcOutcome(false, false, "Placa NVIDIA indisponível.");
        Busy = true;
        uint? previousCap = _currentCap;
        _svc.ArmWatchdog(); // se o PC travar nos próximos 30 min, o perfil não é reaplicado sozinho
        GpuOcOutcome? appliedOutcome = null;
        try
        {
            var outcome = await Task.Run(() => GpuOcTransaction.Apply(_gpu, mw, cap, previousCap, Wait)).ConfigureAwait(false);
            if (outcome.Applied)
            {
                appliedOutcome = outcome;
                // Arma a janela de confirmação antes de persistir nas configurações, para erro de gravação não deixar OC sem prazo.
                if (askToKeep)
                {
                    _managedGpuBeforePending = _managedGpu;
                    _managedGpu = new GpuManagedAdjustment(HardwareId, mw, cap);
                    if (outcome.PreviousMw is uint pm)
                        _confirmSession.Arm(pm, previousCap, TimeSpan.FromSeconds(KeepSeconds));
                }

                Infrastructure.AppLog.Info("oc", outcome.Message);
                ResultText = outcome.Message + (askToKeep && outcome.PreviousMw != null ? $" Manter? Sem resposta em {KeepSeconds} s, volta ao anterior." : "");
                SetCap(cap);
                return outcome;
            }
            else
            {
                if (outcome.Restored) _svc.DisarmWatchdog(); // nada ficou valendo
                Infrastructure.AppLog.Error("oc", outcome.Message);
                ResultText = outcome.Message;
                return outcome;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Infrastructure.AppLog.Error("oc", ex);
            if (appliedOutcome != null)
            {
                ResultText = appliedOutcome.Message + $" (Aviso: falha ao salvar configurações: {ex.Message})";
                return appliedOutcome;
            }
            ResultText = "Erro ao aplicar: " + ex.Message;
            return new GpuOcOutcome(false, false, ResultText);
        }
        finally
        {
            Busy = false;
            UpdateState();
        }
    }

    private void SetCap(uint? cap)
    {
        _currentCap = cap;
        _settings.Mutate(() => { _settings.OcAppliedCapMhz = cap; _settings.OcAppliedCapAtUtc = cap != null ? DateTime.UtcNow : null; });
        _save();
    }

    [RelayCommand]
    private void Keep()
    {
        if (!_confirmSession.Confirm()) return;
        ResultText = "Ajuste mantido. Rode o verificador para confirmar a estabilidade.";
    }

    [RelayCommand]
    private Task Revert() => RevertWithResultAsync();

    internal async Task<GpuOcOutcome> RevertWithResultAsync()
    {
        _lastRevertOutcome = null;
        bool ok = await _confirmSession.RevertAsync().ConfigureAwait(false);
        return _lastRevertOutcome ?? new GpuOcOutcome(ok, ok, ResultText);
    }

    private async Task<bool> RevertPendingCoreAsync(OcPendingAdjustment before)
    {
        var outcome = await ApplyAsync(before.PreviousPowerMw, before.PreviousCapMhz, askToKeep: false).ConfigureAwait(false);
        _lastRevertOutcome = outcome;
        if (outcome.Applied)
        {
            _managedGpu = _managedGpuBeforePending;
            _managedGpuBeforePending = null;
            PowerW = Math.Clamp(before.PreviousPowerMw / 1000.0, PowerMinW, PowerMaxW);
            CapIndex = Math.Max(0, OcClockState.SelectedChip(_caps.Select(c => c.Cap).ToList(), before.PreviousCapMhz));
            ResultText = "Voltou ao ajuste anterior. " + outcome.Message;
            return true;
        }
        ResultText = "Não foi possível voltar ao ajuste anterior: " + outcome.Message;
        return false;
    }

    [RelayCommand]
    private void Reset()
    {
        if (_gpu == null) return;
        if (!_svc.IsAdmin()) { ResultText = "Abra o tHg Optimization como administrador para mudar a placa de vídeo."; return; }
        var (power, clock) = _gpu.ResetToDefault();
        if (clock == 0) SetCap(null);
        if (_gpu.PowerDefaultMw() is uint def) PowerW = Math.Clamp(def / 1000.0, PowerMinW, PowerMaxW);
        CapIndex = 0;
        var (complete, message) = OcWatchdog.DescribeReset(power, clock, Nvml.Explain);
        if (complete)
        {
            _svc.DisarmWatchdog(); // parcial: o aviso fica, porque parte do ajuste continua valendo
            _confirmSession.Clear();
            _managedGpu = null;
            _managedGpuBeforePending = null;
        }
        ResultText = message;
        UpdateState();
    }

    // ------------------------------------------------------------ perfis

    private void RefreshProfiles()
    {
        var list = _settings.CopyList(s => s.OcProfiles);
        ProfilesText = string.Join("\n", Enumerable.Range(0, ProfileSlots).Select(i =>
            list.ElementAtOrDefault(i) is { } p ? $"{i + 1}: {p.PowerW:0} W · {(p.CapMhz is uint c ? $"{c} MHz" : "sem teto")}" : $"{i + 1}: vazio"));
    }

    [RelayCommand]
    private void SaveProfile(string? slot)
    {
        if (!int.TryParse(slot, out int k) || k < 1 || k > ProfileSlots || _gpu == null) return;
        var p = new OcProfile(Math.Round(PowerW), _caps.ElementAtOrDefault(CapIndex).Cap);
        _settings.Mutate(() =>
        {
            while (_settings.OcProfiles.Count < ProfileSlots) _settings.OcProfiles.Add(null);
            _settings.OcProfiles[k - 1] = p;
        });
        _save();
        RefreshProfiles();
        ResultText = $"Perfil {k} salvo.";
    }

    private string? SafeHardwareToken()
    {
        try { return _svc.CurrentHardwareToken?.Invoke(); }
        catch { return null; }
    }

    [RelayCommand]
    private async Task LoadProfile(string? slot)
    {
        if (!int.TryParse(slot, out int k) || _gpu == null || _settings.Read(s => s.OcProfiles.ElementAtOrDefault(k - 1)) is not OcProfile p) return;
        if (_svc.CurrentHardwareToken != null && !string.Equals(SafeHardwareToken(), _capturedHardwareToken, StringComparison.Ordinal))
        {
            ResultText = "A placa de vídeo mudou ou foi removida. Atualize o painel antes de aplicar o perfil.";
            return;
        }
        if (!_svc.IsAdmin()) { ResultText = "Abra o tHg Optimization como administrador para mudar a placa de vídeo."; return; }
        if (!await ConfirmRiskAsync()) return;
        PowerW = Math.Clamp(p.PowerW, PowerMinW, PowerMaxW);
        _caps = OcClockState.Choices(_gpu.MaxClockMhz(), p.CapMhz);
        CapLabels = _caps.Select(c => c.Label).ToArray();
        CapIndex = Math.Max(0, OcClockState.SelectedChip(_caps.Select(c => c.Cap).ToList(), p.CapMhz));
        await ApplyAsync((uint)Math.Round(PowerW * 1000), p.CapMhz, askToKeep: true);
    }

    partial void OnAutoProfileChanged(bool value)
    {
        _settings.Mutate(() => _settings.OcAutoProfile = value ? 0 : -1);
        _save();
    }

    /// <summary>
    /// Ao abrir o app: aplica o perfil 1 se o usuário pediu, se a placa é a mesma do aceite e se o PC não travou nem o driver caiu depois
    /// do último ajuste. Devolve o que aconteceu, ou null se não havia o que fazer.
    /// </summary>
    public static string? AutoApply(AppSettings s, IGpuTuningInfo? gpu, string hardwareId, Func<string?> watchdogBlock, Action arm, Action disarm)
    {
        if (gpu == null || s.OcAutoProfile < 0 || s.Read(x => x.OcProfiles.ElementAtOrDefault(x.OcAutoProfile)) is not OcProfile p) return null;
        if (!OcRisk.IsAccepted(s.OcRiskAccepted, s.OcRiskHardwareId, hardwareId)) return "Perfil de overclock não aplicado: a placa de vídeo mudou e o aviso de risco precisa ser aceito de novo.";
        if (watchdogBlock() is { } why)
        {
            s.Mutate(() => s.OcAutoProfile = -1);
            return $"Perfil de overclock não aplicado e desligado: {why}";
        }
        arm();
        uint? previous = OcClockState.RestoredCap(s.OcAppliedCapMhz, s.OcAppliedCapAtUtc, BootTimeUtc());
        var outcome = GpuOcTransaction.Apply(gpu, (uint)Math.Round(p.PowerW * 1000), p.CapMhz, previous);
        if (outcome.Applied) s.Mutate(() => { s.OcAppliedCapMhz = p.CapMhz; s.OcAppliedCapAtUtc = p.CapMhz != null ? DateTime.UtcNow : null; });
        else if (outcome.Restored) disarm();
        return outcome.Message;
    }

    // ------------------------------------------------------------ relógio da janela

    public void Tick()
    {
        if (_verifying) TickVerify();
        if (VramRunning) TickVram();
    }

    // ------------------------------------------------------------ verificador de estabilidade

    [RelayCommand]
    private async Task Verify()
    {
        if (VerifyRunning)
        {
            StressTester? runningStress;
            Task? finishTask;
            lock (_verifyGate)
            {
                if (!_verifying) return;
                runningStress = _stress;
                finishTask = _verifyFinishTcs?.Task;
                if (runningStress?.State == StressRunState.Running)
                    _verifyStoppedByUser = true;
            }
            if (runningStress != null)
            {
                var snap = await runningStress.StopAsync().ConfigureAwait(false);
                FinishVerifyOnce(snap);
                if (finishTask != null) await finishTask.ConfigureAwait(false);
            }
            return;
        }
        if (!Idle) return;
        bool cpu = TargetIndex != 1, gpu = TargetIndex != 0;
        var duration = Durations[Math.Clamp(DurationIndex, 0, Durations.Length - 1)];
        _verifyLabel = Label.Trim().Length > 0 ? Label.Trim() : "sem descrição";
        var (count, handle) = _svc.Whea();
        var stress = _svc.NewStress();
        lock (_verifyGate)
        {
            _wheaHandle = handle;
            _stress = stress;
            _verifyFinishTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _verifying = true;
            _verifyStoppedByUser = false;
            _verifyTestedGpu = gpu;
        }
        stress.RunCompleted += OnVerifyRunCompleted;
        IStressLoad? load = gpu ? _svc.GpuWorker(new GpuWorkerRequest(GpuWorkerRequest.Burn, 1920, 1080, Msaa: 4, Shells: 128, Iterations: 48,
                                                                      Seconds: (int)duration.TotalSeconds, Adapter: _svc.Sensors.GpuName())) : null;
        stress.Start(cpu, ram: cpu, 0.6, duration, _svc.Sensors.CpuTemp, gpu ? _svc.Sensors.GpuTemp : null, count, load,
                     _svc.Sensors.CpuTempSample, gpu ? _svc.Sensors.GpuTempSample : null);
        SetVerifyReportedActive(true);
        VerifyRunning = true;
        VerdictText = "";
        VerifyStatus = $"Stress {TargetLabels[TargetIndex]} por {duration.TotalMinutes:0} min…";
    }

    private void OnVerifyRunCompleted(StressSnapshot snap) => FinishVerifyOnce(snap);

    private void TickVerify()
    {
        StressTester? stress;
        lock (_verifyGate) stress = _stress;
        if (stress == null) return;
        if (stress.Running) { VerifyStatus = stress.Snapshot().LiveLine(Read(_svc.Sensors.CpuTemp), Read(_svc.Sensors.CpuPower)); return; }
        if (stress.State == StressRunState.Idle) FinishVerifyOnce(stress.Snapshot());
    }

    private static double? Read(Func<double?> f)
    {
        try { return f(); } catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    internal static (string Verdict, bool Stable, string Why) EvaluateVerifyOutcome(StressSnapshot snap, bool stoppedByUser)
    {
        if (snap.Verdict == StressVerdict.Failed)
            return ("INSTÁVEL", false, "Volte um passo no ajuste e teste de novo.");
        if (stoppedByUser || snap.Verdict == StressVerdict.Cancelled)
            return ("CANCELADO", false, snap.StopReason ?? "Parado antes do fim.");
        if (snap.Verdict == StressVerdict.Passed)
            return ("ESTÁVEL", true, $"Nenhum erro em {snap.Elapsed.TotalMinutes:0} min. Para Curve Optimizer, use o PC normalmente por um dia e confira os erros recentes.");
        string why = !snap.ThermalProtection
            ? "Sem sensor de temperatura: resultado inconclusivo por telemetria insuficiente."
            : !snap.WheaAvailable
                ? "Erros de hardware (WHEA) indisponíveis ou não vigiados: resultado inconclusivo por telemetria insuficiente."
                : snap.StopReason ?? "Teste encerrado antes de cumprir toda a duração pedida.";
        return ("INCONCLUSIVO", false, why);
    }

    private void FinishVerifyOnce(StressSnapshot snap)
    {
        StressTester? stress;
        IDisposable? whea;
        TaskCompletionSource? finishTcs;
        bool stoppedByUser;
        lock (_verifyGate)
        {
            if (!_verifying) return;
            _verifying = false;
            stress = _stress;
            whea = _wheaHandle;
            finishTcs = _verifyFinishTcs;
            _wheaHandle = null;
            stoppedByUser = _verifyStoppedByUser;
        }
        try
        {
            if (stress != null) stress.RunCompleted -= OnVerifyRunCompleted;
            whea?.Dispose();
            var (verdict, stable, why) = EvaluateVerifyOutcome(snap, stoppedByUser);
            // Só desfaz ajuste da GPU quando a sessão gerida pelo tHg alterou esta placa (ou há transação pendente).
            bool hasPending = _confirmSession.HasPending;
            bool managedOnThisGpu = _managedGpu is { } managed && string.Equals(managed.HardwareId, HardwareId, StringComparison.Ordinal);
            bool shouldRevertGpu = !stable && !stoppedByUser && _gpu != null &&
                                   (hasPending || (managedOnThisGpu && (_verifyTestedGpu || snap.GpuErrors > 0)));
            if (shouldRevertGpu)
            {
                var resetOutcome = GpuOcTransaction.ResetToDefaultVerified(_gpu!, _currentCap);
                if (resetOutcome.Applied)
                {
                    SetCap(null);
                    _confirmSession.Clear();
                    _managedGpu = null;
                    _managedGpuBeforePending = null;
                    if (_gpu!.PowerDefaultMw() is uint def) PowerW = Math.Clamp(def / 1000.0, PowerMinW, PowerMaxW);
                    CapIndex = 0;
                    _svc.DisarmWatchdog();
                    why += " Ajuste da GPU revertido para segurança: " + resetOutcome.Message;
                }
                else
                {
                    why += " Falha ao reverter ajuste da GPU: " + resetOutcome.Message;
                }
                UpdateState();
            }
            else if (!stable && !stoppedByUser && _gpu != null && !managedOnThisGpu && !hasPending)
            {
                if (_gpu.PowerLimitMw() is uint cur && _gpu.PowerDefaultMw() is uint def && cur != def)
                    why += " Aviso: o ajuste de GPU feito fora do tHg foi mantido e deve ser conferido no programa que o aplicou.";
            }
            VerdictText = $"{verdict} · {_verifyLabel}\n{why}\n\n{snap.Summary()}";
            VerifyStatus = $"Concluído em {snap.Elapsed:mm\\:ss}.";
            if (!stoppedByUser)
            {
                var record = new BenchRecord(DateTime.Now, "oc", stable ? 1.0 : 0.15, $"{(stable ? "estável" : verdict)} · {_verifyLabel} · {TargetLabels[TargetIndex]}");
                _settings.Mutate(() => _settings.BenchRecords.Insert(0, record));
                _save();
                RefreshHistory();
            }
            VerifyRunning = false;
            SetVerifyReportedActive(false);
        }
        finally
        {
            finishTcs?.TrySetResult();
        }
    }

    private void SetVerifyReportedActive(bool active)
    {
        if (_verifyReportedActive == active) return;
        _verifyReportedActive = active;
        _svc.SetStressActive?.Invoke(active);
    }

    private void RefreshHistory()
    {
        var list = _settings.CopyList(s => s.BenchRecords.Where(r => r.Test == "oc"));
        HistoryText = list.Count == 0 ? "" : "Verificações anteriores:\n" + string.Join("\n", list.Take(10).Select(r => $"• {r.Date:dd/MM HH:mm} · {r.Summary}"));
    }

    // ------------------------------------------------------------ VRAM

    [RelayCommand]
    private void Vram()
    {
        if (VramRunning) { _vram?.Stop(); FinishVram("Parado pelo usuário."); return; }
        if (!Idle) return;
        var duration = VramDurations[Math.Clamp(VramDurationIndex, 0, VramDurations.Length - 1)];
        var vram = _svc.GpuWorker(new GpuWorkerRequest(GpuWorkerRequest.Vram, Seconds: (int)duration.TotalSeconds, Adapter: _svc.Sensors.GpuName(), VramPercent: 70));
        lock (_vramGate)
        {
            _vram = vram;
            _vramUntil = Now() + duration + TimeSpan.FromSeconds(30);
            _vramTimer?.Dispose();
            _vramTimer = _time.CreateTimer(_ =>
            {
                GpuWorkerClient? cur;
                lock (_vramGate) cur = _vram;
                if (cur != null && Now() > _vramUntil)
                {
                    cur.Stop();
                    FinishVram("O teste passou do tempo sem responder.");
                }
            }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
        vram.Start();
        _ = vram.Completion.ContinueWith(_ => FinishVram(null), TaskScheduler.Default);
        VramRunning = true;
        VramText = "Reservando a memória de vídeo…";
    }

    private void TickVram()
    {
        GpuWorkerClient? v;
        lock (_vramGate) v = _vram;
        if (v == null) return;
        if (v.Failure != null || v.Completion.IsCompleted) { FinishVram(null); return; }
        if (Now() > _vramUntil) { v.Stop(); FinishVram("O teste passou do tempo sem responder."); return; }
        VramText = v.TestedGb > 0
            ? $"{v.TestedGb:0.0} GB em teste · {v.Progress:P0} · {v.Errors} erro(s)"
            : "Reservando a memória de vídeo…";
    }

    private void FinishVram(string? stopped)
    {
        GpuWorkerClient? v;
        ITimer? timer;
        lock (_vramGate)
        {
            v = _vram;
            timer = _vramTimer;
            _vram = null;
            _vramTimer = null;
        }
        timer?.Dispose();
        VramRunning = false;
        if (v == null) return;
        double checkedGb = v.VerifiedGb > 0 ? v.VerifiedGb : v.TestedGb;
        string gb = checkedGb > 0 ? $"{checkedGb:0.0} GB" : "a memória";
        VramText = v.Errors > 0 ? $"REPROVADO: {v.Errors} erro(s) em {gb}. Se a memória da GPU tem overclock, volte um passo."
                 : stopped ?? v.Failure ?? (v.Cancelled ? "Interrompido antes de concluir."
                 : v.Result != null ? $"APROVADO: {gb} conferidos sem erro ({v.Result.Message})." : "O teste terminou sem resultado.");
        v.Dispose();
    }

    // ------------------------------------------------------------ offset de clock (experimental, atrás da trava)

    [RelayCommand]
    private async Task ApplyOffset()
    {
        if (_offset == null || !Idle) return;
        if (!OffsetBeta) { OffsetText = GateText; return; }
        if (!await ConfirmRiskAsync()) return;
        bool aboveSafe = _offset.Vendor == OcVendor.AmdGpu && OffsetMhz > OcLimits.AmdGpuMaxSafeOcMhz;
        if (aboveSafe && !await _svc.Confirm("Acima da faixa segura", $"+{OffsetMhz} MHz passa da faixa segura (+{OcLimits.AmdGpuMaxSafeOcMhz}). Continuar?", "Continuar", "Cancelar"))
            return;
        var r = await Task.Run(() => _offset.Apply(new OcRequest(_offset.Vendor, OffsetMhz, aboveSafe)));
        OffsetText = r.Message;
        if (r.Status != OcStatus.Applied) return;
        // Vigia: WHEA/TDR ou temperatura no limite desfazem; sem "está estável" em 2 min, desfaz também.
        var (count, handle) = _svc.Whea();
        _offsetWatch?.Dispose();
        _offsetWhea?.Dispose();
        _offsetWhea = handle;
        _offsetWatch = new OcRollbackWatchdog(_offset, count ?? (() => 0));
        _offsetWatch.RolledBack += reason => Avalonia.Threading.Dispatcher.UIThread.Post(() => { OffsetPending = false; OffsetText = "Offset desfeito: " + reason; });
        _offsetWatch.StartBackgroundMonitor(TimeSpan.FromMinutes(2));
        OffsetPending = true;
        OffsetText += " Jogue ou rode o verificador e confirme em até 2 min, ou ele volta sozinho.";
    }

    [RelayCommand]
    private void ConfirmOffset()
    {
        _offsetWatch?.Confirm();
        OffsetPending = false;
        OffsetText = "Offset mantido. O vigia continua: erro de hardware ou temperatura no limite desfazem o ajuste.";
    }

    [RelayCommand]
    private async Task RestoreOffset()
    {
        if (_offset == null) return;
        if (_offsetWatch != null) await _offsetWatch.StopBackgroundMonitorAsync();
        var r = await Task.Run(_offset.Restore);
        OffsetPending = false;
        OffsetText = r.Message;
    }

    public void Dispose()
    {
        StressTester? stress;
        bool verifying;
        lock (_verifyGate)
        {
            verifying = _verifying;
            stress = _stress;
            if (verifying && stress?.State == StressRunState.Running)
                _verifyStoppedByUser = true;
        }
        if (verifying && stress != null)
        {
            var snap = stress.StopAsync().GetAwaiter().GetResult();
            FinishVerifyOnce(snap);
        }
        GpuWorkerClient? vram;
        ITimer? vramTimer;
        lock (_vramGate)
        {
            vram = _vram;
            vramTimer = _vramTimer;
            _vram = null;
            _vramTimer = null;
        }
        vramTimer?.Dispose();
        vram?.Stop();
        vram?.Dispose();
        _offsetWatch?.Dispose();
        _offsetWhea?.Dispose();
        _wheaHandle?.Dispose();
        _confirmSession.Dispose();
        GC.SuppressFinalize(this);
    }
}
