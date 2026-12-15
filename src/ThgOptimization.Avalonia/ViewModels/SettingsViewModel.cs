using System.Collections.ObjectModel;
using System.IO;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ThgOptimization.ViewModels;

/// <summary>Opções de comportamento e atualizações guardadas nas configurações.</summary>
public sealed record SettingsOptions(bool CloseToTray, bool AutoCheckUpdates, bool BetaUpdates, bool AlertsEnabled);

/// <summary>O que a página Configurações usa de fora. Os testes trocam tudo por falsos.</summary>
public sealed record SettingsServices(
    Func<SettingsOptions> ReadOptions,
    Action<SettingsOptions> SaveOptions,
    Func<string> ReadThemeMode,
    Action<string> ApplyAndSaveTheme,
    Func<Task> CheckUpdate,
    Func<string> ExportJson,
    Func<string, Task<string?>> SaveBackupFile,
    Func<Task<string?>> OpenBackupFile,
    Func<string, string, string, string?, Task<bool>> Confirm,
    Func<string, (int Applied, string? Error)> ImportJson,
    Func<Infrastructure.CryptoVault.VaultHealth> InspectVault,
    Func<Infrastructure.MemorySnapshot> ReadMemory,
    Action TrimMemory,
    Action<string, string> Toast,
    Func<Task<Infrastructure.AgentResponse?>> GetAgentStatus,
    Func<Task<bool>> StartAgent,
    Func<string> ReadLog,
    Func<HotkeyAction, HotkeyBinding> GetHotkey,
    Func<HotkeyAction, bool> HotkeyActive,
    Action<HotkeyAction> ResetHotkey,
    Action<HotkeyAction> DisableHotkey,
    Func<HotkeyAction, uint, uint, string?> TryRebindHotkey,
    Func<bool> ReadStartWithWindows,
    Func<bool, StartWithWindowsResult> SetStartWithWindows,
    Func<bool> ReadAgentWithWindows,
    Func<bool, AgentWithWindowsResult> SetAgentWithWindows,
    Action<Action>? PostToUi = null);

/// <summary>Uma linha da seção de atalhos globais em Configurações.</summary>
public sealed partial class HotkeyRow : ObservableObject
{
    private readonly Action<HotkeyAction> _onCapture;
    private readonly Action<HotkeyAction> _onReset;
    private readonly Action<HotkeyAction> _onDisable;

    public HotkeyRow(
        HotkeyAction action,
        string title,
        Action<HotkeyAction> onCapture,
        Action<HotkeyAction> onReset,
        Action<HotkeyAction> onDisable)
    {
        Action = action;
        Title = title;
        _onCapture = onCapture;
        _onReset = onReset;
        _onDisable = onDisable;
    }

    public HotkeyAction Action { get; }
    public string Title { get; }

    [ObservableProperty] private string _keyText = "";
    [ObservableProperty] private string _hintText = "";
    [ObservableProperty] private bool _isWarn;

    [RelayCommand]
    private void Capture() => _onCapture(Action);

    [RelayCommand]
    private void Reset() => _onReset(Action);

    [RelayCommand]
    private void Disable() => _onDisable(Action);
}

/// <summary>
/// Página Configurações: tema, comportamento, atualizações, backup, atalhos globais, cofre, agente e registro local.
/// A captura de tecla fica no code-behind (usa eventos da janela). Sem Avalonia: roda nos testes.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsServices _svc;
    private readonly Action<Action> _postToUi;
    private bool _loading;
    private DateTime _lastDiagnostics;
    private bool _diagnosticsRunning;
    private bool _agentRefreshRunning;
    private bool _applyingStartWithWindows;
    private bool _applyingAgentWithWindows;
    private int _startWithWindowsGeneration;
    private int _agentWithWindowsGeneration;
    private Task _startWithWindowsTask = Task.CompletedTask;
    private Task _agentWithWindowsTask = Task.CompletedTask;

    public SettingsViewModel(SettingsServices services, string? appVersion = null, SelfTestViewModel? selfTest = null)
    {
        _svc = services;
        _postToUi = services.PostToUi ?? (static action => Dispatcher.UIThread.Post(action));
        SelfTest = selfTest;
        _versionText = $"Versão instalada: {appVersion ?? AppUpdater.Current.ToString()}";
        foreach (var a in GlobalHotkeys.All)
            Hotkeys.Add(new HotkeyRow(a, GlobalHotkeys.Title(a), RequestCapture, ResetHotkey, DisableHotkey));
    }

    public SelfTestViewModel? SelfTest { get; }

    /// <summary>Disparado quando o usuário clica no botão de atalho para gravar uma nova combinação.</summary>
    public event Action<HotkeyAction>? CaptureRequested;

    public ObservableCollection<HotkeyRow> Hotkeys { get; } = new();

    // ---- Aparência ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsThemeSystem), nameof(IsThemeDark), nameof(IsThemeObsidian), nameof(IsThemeLight))]
    private string _themeMode = ThemeModes.System;

    public bool IsThemeSystem => string.Equals(ThemeMode, ThemeModes.System, StringComparison.OrdinalIgnoreCase);
    public bool IsThemeDark => string.Equals(ThemeMode, ThemeModes.Dark, StringComparison.OrdinalIgnoreCase);
    public bool IsThemeObsidian => string.Equals(ThemeMode, ThemeModes.Obsidian, StringComparison.OrdinalIgnoreCase);
    public bool IsThemeLight => string.Equals(ThemeMode, ThemeModes.Light, StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private void SelectTheme(string mode)
    {
        ThemeMode = mode;
        _svc.ApplyAndSaveTheme(mode);
    }

    // ---- Comportamento e atualizações ----
    [ObservableProperty] private bool _closeToTray;
    [ObservableProperty] private bool _autoCheckUpdates;
    [ObservableProperty] private bool _betaUpdates;
    [ObservableProperty] private bool _alertsEnabled;
    [ObservableProperty] private string _versionText = "";
    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private bool _startWithWindowsBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStartWithWindowsMessage))]
    private string _startWithWindowsMessage = "";

    public bool HasStartWithWindowsMessage => !string.IsNullOrEmpty(StartWithWindowsMessage);

    [ObservableProperty] private bool _agentWithWindows;
    [ObservableProperty] private bool _agentWithWindowsBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAgentWithWindowsMessage))]
    private string _agentWithWindowsMessage = "";

    public bool HasAgentWithWindowsMessage => !string.IsNullOrEmpty(AgentWithWindowsMessage);

    internal Task StartWithWindowsOperation => _startWithWindowsTask;
    internal Task AgentWithWindowsOperation => _agentWithWindowsTask;

    public void LoadOptions()
    {
        var o = _svc.ReadOptions();
        _loading = true;
        try
        {
            CloseToTray = o.CloseToTray;
            AutoCheckUpdates = o.AutoCheckUpdates;
            BetaUpdates = o.BetaUpdates;
            AlertsEnabled = o.AlertsEnabled;
        }
        finally { _loading = false; }
        StartWithWindowsMessage = "";
        AgentWithWindowsMessage = "";
        QueueStartWithWindowsRead();
        QueueAgentWithWindowsRead();
    }

    private void QueueStartWithWindowsRead()
    {
        StartWithWindowsBusy = true;
        int generation = ++_startWithWindowsGeneration;
        _startWithWindowsTask = Task.Run(() =>
        {
            bool enabled;
            try { enabled = _svc.ReadStartWithWindows(); }
            catch (Exception ex)
            {
                Infrastructure.AppLog.Warn("inicializacao", ex);
                _postToUi(() =>
                {
                    if (generation != _startWithWindowsGeneration) return;
                    StartWithWindowsBusy = false;
                });
                return;
            }
            _postToUi(() =>
            {
                if (generation != _startWithWindowsGeneration) return;
                ApplyStartWithWindowsValue(enabled);
                StartWithWindowsBusy = false;
            });
        });
    }

    private void QueueAgentWithWindowsRead()
    {
        AgentWithWindowsBusy = true;
        int generation = ++_agentWithWindowsGeneration;
        _agentWithWindowsTask = Task.Run(() =>
        {
            bool enabled;
            try { enabled = _svc.ReadAgentWithWindows(); }
            catch (Exception ex)
            {
                Infrastructure.AppLog.Warn("inicializacao", ex);
                _postToUi(() =>
                {
                    if (generation != _agentWithWindowsGeneration) return;
                    AgentWithWindowsBusy = false;
                });
                return;
            }
            _postToUi(() =>
            {
                if (generation != _agentWithWindowsGeneration) return;
                ApplyAgentWithWindowsValue(enabled);
                AgentWithWindowsBusy = false;
            });
        });
    }

    private void ApplyStartWithWindowsValue(bool enabled)
    {
        _applyingStartWithWindows = true;
        try { StartWithWindows = enabled; }
        finally { _applyingStartWithWindows = false; }
    }

    private void ApplyAgentWithWindowsValue(bool enabled)
    {
        _applyingAgentWithWindows = true;
        try { AgentWithWindows = enabled; }
        finally { _applyingAgentWithWindows = false; }
    }

    private void QueueStartWithWindowsChange(bool desired)
    {
        StartWithWindowsBusy = true;
        int generation = ++_startWithWindowsGeneration;
        _startWithWindowsTask = Task.Run(() =>
        {
            StartWithWindowsResult result;
            try { result = _svc.SetStartWithWindows(desired); }
            catch (Exception ex)
            {
                Infrastructure.AppLog.Warn("inicializacao", ex);
                result = StartWithWindowsResult.Failure(!desired,
                    "Não foi possível alterar a opção \"Iniciar com o Windows\".");
            }
            _postToUi(() =>
            {
                if (generation != _startWithWindowsGeneration) return;
                ApplyStartWithWindowsValue(result.Enabled);
                StartWithWindowsMessage = result.Ok
                    ? ""
                    : result.Message ?? "Não foi possível alterar a opção \"Iniciar com o Windows\".";
                StartWithWindowsBusy = false;
            });
        });
    }

    private void QueueAgentWithWindowsChange(bool desired)
    {
        AgentWithWindowsBusy = true;
        int generation = ++_agentWithWindowsGeneration;
        _agentWithWindowsTask = Task.Run(() =>
        {
            AgentWithWindowsResult result;
            try { result = _svc.SetAgentWithWindows(desired); }
            catch (Exception ex)
            {
                Infrastructure.AppLog.Warn("inicializacao", ex);
                result = AgentWithWindowsResult.Failure(!desired,
                    "Não foi possível alterar a opção \"Iniciar o agente com o Windows\".");
            }
            _postToUi(() =>
            {
                if (generation != _agentWithWindowsGeneration) return;
                ApplyAgentWithWindowsValue(result.Enabled);
                AgentWithWindowsMessage = result.Ok
                    ? ""
                    : result.Message ?? "Não foi possível alterar a opção \"Iniciar o agente com o Windows\".";
                AgentWithWindowsBusy = false;
            });
        });
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading) return;
        if (_applyingStartWithWindows || _applyingAgentWithWindows) return;
        if (e.PropertyName is nameof(CloseToTray) or nameof(AutoCheckUpdates) or nameof(BetaUpdates) or nameof(AlertsEnabled))
        {
            _svc.SaveOptions(new SettingsOptions(CloseToTray, AutoCheckUpdates, BetaUpdates, AlertsEnabled));
            return;
        }
        if (e.PropertyName == nameof(StartWithWindows))
        {
            if (StartWithWindowsBusy) return;
            QueueStartWithWindowsChange(StartWithWindows);
            return;
        }
        if (e.PropertyName == nameof(AgentWithWindows))
        {
            if (AgentWithWindowsBusy) return;
            QueueAgentWithWindowsChange(AgentWithWindows);
        }
    }

    [RelayCommand]
    private async Task CheckUpdate()
    {
        try
        {
            await _svc.CheckUpdate();
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Warn("atualizacao", ex);
        }
    }

    // ---- Backup ----
    [ObservableProperty] private string _backupText = "";

    [RelayCommand]
    private async Task ExportSettings()
    {
        try
        {
            string json = _svc.ExportJson();
            if (await _svc.SaveBackupFile(json) is { } fileName)
                BackupText = $"Exportado: {fileName}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BackupText = "Não deu para gravar o arquivo: " + ex.Message;
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Warn("backup", ex);
        }
    }

    [RelayCommand]
    private async Task ImportSettings()
    {
        try
        {
            if (await _svc.OpenBackupFile() is not { } json) return;
            if (json.Length > 4_000_000)
            {
                BackupText = "Arquivo grande demais para ser um backup do tHg.";
                return;
            }
            if (!await _svc.Confirm(
                    "Importar configurações?",
                    "As preferências atuais (perfis de jogo, GAME BOOST, overlay, atalhos e tema) serão trocadas pelas do arquivo. O sistema não muda agora.",
                    "Importar", "Cancelar"))
                return;
            var (applied, error) = _svc.ImportJson(json);
            if (error != null)
            {
                BackupText = error;
                return;
            }
            LoadAll();
            BackupText = $"{applied} preferência(s) importada(s). Atalhos novos valem depois de reabrir o app.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BackupText = "Não deu para ler o arquivo: " + ex.Message;
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Warn("backup", ex);
        }
    }

    // ---- Atalhos globais ----
    private HotkeyRow? FindRow(HotkeyAction a)
    {
        foreach (var row in Hotkeys)
            if (row.Action == a) return row;
        return null;
    }

    public void RefreshHotkeys()
    {
        foreach (var a in GlobalHotkeys.All)
            RefreshHotkey(a);
    }

    public void RefreshHotkey(HotkeyAction a, string? message = null, bool warn = false)
    {
        if (FindRow(a) is not { } row) return;
        var b = _svc.GetHotkey(a);
        row.KeyText = GlobalHotkeys.Text(b);
        bool active = _svc.HotkeyActive(a);
        row.HintText = message
            ?? (b.Disabled
                ? "Desligado."
                : active
                    ? GlobalHotkeys.Description(a)
                    : $"{GlobalHotkeys.Text(b)} já é usado por outro programa: este atalho não está ativo. Escolha outro.");
        row.IsWarn = message != null ? warn : !b.Disabled && !active;
    }

    public void BeginCaptureVisual(HotkeyAction a)
    {
        if (FindRow(a) is not { } row) return;
        row.KeyText = "Pressione o atalho…";
        row.HintText = "Use Ctrl ou Alt com uma letra, um número ou uma tecla F, ou uma tecla F sozinha. Esc cancela.";
        row.IsWarn = false;
    }

    public void SetHotkeyMessage(HotkeyAction a, string message, bool warn = false)
    {
        if (FindRow(a) is not { } row) return;
        row.HintText = message;
        row.IsWarn = warn;
    }

    public void ApplyCapturedHotkey(HotkeyAction a, uint mods, uint vk)
    {
        string? error = _svc.TryRebindHotkey(a, mods, vk);
        RefreshHotkey(a, error ?? "Atalho salvo. Funciona dentro do jogo e com o tHg na bandeja.", warn: error != null);
    }

    private void RequestCapture(HotkeyAction a)
    {
        BeginCaptureVisual(a);
        CaptureRequested?.Invoke(a);
    }

    private void ResetHotkey(HotkeyAction a)
    {
        _svc.ResetHotkey(a);
        RefreshHotkey(a);
    }

    private void DisableHotkey(HotkeyAction a)
    {
        _svc.DisableHotkey(a);
        RefreshHotkey(a);
    }

    // ---- Cofre, memória e agente ----
    [ObservableProperty] private string _vaultText = "";
    [ObservableProperty] private string _memoryText = "";
    [ObservableProperty] private string _agentText = "Verificando o ThgAgent…";
    [ObservableProperty] private bool _showStartAgent;
    [ObservableProperty] private bool _startingAgent;

    public Task RefreshDiagnosticsAsync() => RefreshDiagnosticsCoreAsync(DateTime.UtcNow);

    private async Task RefreshDiagnosticsCoreAsync(DateTime utcNow)
    {
        if (_diagnosticsRunning) return;
        _diagnosticsRunning = true;
        _lastDiagnostics = utcNow;
        try
        {
            var (vault, mem) = await Task.Run(() =>
            {
                string v;
                try
                {
                    var vh = _svc.InspectVault();
                    v = $"Cofre: {vh.CipherSuite} · Chave mestra: {(vh.MasterKeyPresent ? "ativa" : "pendente")} · Cifrados: {vh.EncryptedFiles} · Texto claro: {vh.PlaintextFiles} (settings.json / backups.json / sessions.json)";
                }
                catch (UnauthorizedAccessException)
                {
                    v = "Cofre: AES-256-GCM + HKDF-SHA256 + DPAPI · Pasta protegida requer elevação";
                }
                return (v, "Memória UI: " + _svc.ReadMemory().Summary);
            });
            VaultText = vault;
            MemoryText = mem;
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("diagnostico", ex); }
        finally { _diagnosticsRunning = false; }
    }

    [RelayCommand]
    private void TrimHeap()
    {
        long before = _svc.ReadMemory().GcHeapMb;
        _svc.TrimMemory();
        long after = _svc.ReadMemory().GcHeapMb;
        _ = RefreshDiagnosticsAsync();
        _svc.Toast("Memória", $"Memória compactada: {before} MB → {after} MB.");
    }

    /// <summary>Mostra o estado do agente sem precisar de clique. "Iniciar" só aparece quando ele não responde.</summary>
    [RelayCommand]
    public async Task RefreshAgentStatusAsync()
    {
        if (_agentRefreshRunning) return;
        _agentRefreshRunning = true;
        try
        {
            var st = await _svc.GetAgentStatus();
            AgentText = AgentStatusText(st?.Ok == true ? st.Status : null);
            ShowStartAgent = st is not { Ok: true };
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("agente", ex); }
        finally { _agentRefreshRunning = false; }
    }

    [RelayCommand]
    private async Task StartAgentAsync()
    {
        if (StartingAgent) return;
        StartingAgent = true;
        AgentText = "Iniciando o ThgAgent…";
        try
        {
            bool ok = await _svc.StartAgent();
            if (!ok) AgentText = "Não foi possível iniciar o ThgAgent (arquivo ausente ou elevação recusada).";
            else await RefreshAgentStatusAsync();
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Warn("agente", ex);
            AgentText = "Não foi possível iniciar o ThgAgent (arquivo ausente ou elevação recusada).";
        }
        finally { StartingAgent = false; }
    }

    internal static string AgentStatusText(Infrastructure.AgentStatusPayload? p) => p == null
        ? "ThgAgent parado. O app funciona sem ele, mas sem overlay do agente, leitura de NVMe e limpeza de RAM pelo agente."
        : $"ThgAgent v{p.Version} ativo · {(p.Elevated ? "como administrador" : "sem administrador (NVMe e limpeza de RAM indisponíveis)")} · PID {p.Pid} · {p.PrivateMb} MB · ligado há {FormatUptime(p.UptimeSeconds)}";

    private static string FormatUptime(long s) => s < 60 ? $"{s} s" : s < 3600 ? $"{s / 60} min" : $"{s / 3600} h {s % 3600 / 60} min";

    // ---- Registro técnico local ----
    [ObservableProperty] private string _logText = "";

    [RelayCommand]
    public void RefreshLog()
    {
        try
        {
            LogText = _svc.ReadLog();
        }
        catch
        {
            LogText = "Não foi possível ler o registro.";
        }
    }

    // ---- Ciclo de vida ----
    public void LoadAll(bool includeHotkeys = true)
    {
        LoadOptions();
        ThemeMode = _svc.ReadThemeMode();
        if (includeHotkeys) RefreshHotkeys();
        _ = RefreshDiagnosticsAsync();
        _ = RefreshAgentStatusAsync();
        RefreshLog();
    }

    public void Tick(DateTime utcNow)
    {
        if (utcNow - _lastDiagnostics >= TimeSpan.FromSeconds(10))
        {
            _ = RefreshDiagnosticsCoreAsync(utcNow);
            _ = RefreshAgentStatusAsync();
        }
    }
}
