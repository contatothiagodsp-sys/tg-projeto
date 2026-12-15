using System.Diagnostics;
using System.IO;
using ThgOptimization.Infrastructure;
using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Página Configurações com serviços falsos: sem tocar disco, registro, agente ou janela real.</summary>
public class SettingsViewModelTests
{
    private sealed class Fake
    {
        public SettingsOptions Options = new(true, true, false, true);
        public readonly List<SettingsOptions> SavedOptions = new();
        public string Theme = ThemeModes.System;
        public readonly List<string> AppliedThemes = new();
        public int UpdateChecks;
        public string ExportedJson = "{\"thgBackup\":1}";
        public Func<string, Task<string?>> SaveBackupFile = _ => Task.FromResult<string?>("backup.json");
        public Func<Task<string?>> OpenBackupFile = () => Task.FromResult<string?>(null);
        public bool ConfirmResult = true;
        public int ConfirmCalls;
        public Func<string, (int Applied, string? Error)> ImportJson = _ => (2, null);
        public Func<CryptoVault.VaultHealth> InspectVault = () => new(true, "AES-256-GCM + HKDF-SHA256 + DPAPI", 3, 0);
        public Func<MemorySnapshot> ReadMemory = () => new(50, 80, 45, 24);
        public int Trims;
        public readonly List<(string Title, string Message)> Toasts = new();
        public Func<Task<AgentResponse?>> GetAgentStatus = () => Task.FromResult<AgentResponse?>(null);
        public Func<Task<bool>> StartAgent = () => Task.FromResult(false);
        public Func<string> ReadLog = () => "linha 1";
        public readonly Dictionary<HotkeyAction, HotkeyBinding> Hotkeys = GlobalHotkeys.All.ToDictionary(a => a, GlobalHotkeys.Default);
        public readonly Dictionary<HotkeyAction, bool> ActiveHotkeys = GlobalHotkeys.All.ToDictionary(a => a, _ => true);
        public Func<HotkeyAction, uint, uint, string?> TryRebind = (_, _, _) => null;
        public int InspectVaultCalls;
        public int AgentStatusCalls;
        public bool StartWithWindows;
        public Func<bool>? ReadStartWithWindows;
        public readonly List<bool> StartWithWindowsSet = new();
        public Func<bool, StartWithWindowsResult> SetStartWithWindows = enabled => StartWithWindowsResult.Success(enabled);
        public bool AgentWithWindows = true;
        public readonly List<bool> AgentWithWindowsSet = new();
        public Func<bool, AgentWithWindowsResult> SetAgentWithWindows = enabled => AgentWithWindowsResult.Success(enabled);

        public SettingsViewModel Vm(string? version = "3.1.3") => new(new SettingsServices(
            () => Options,
            o => SavedOptions.Add(o),
            () => Theme,
            m => { Theme = m; AppliedThemes.Add(m); },
            () => { UpdateChecks++; return Task.CompletedTask; },
            () => ExportedJson,
            json => SaveBackupFile(json),
            () => OpenBackupFile(),
            (_, _, _, _) => { ConfirmCalls++; return Task.FromResult(ConfirmResult); },
            json => ImportJson(json),
            () => { InspectVaultCalls++; return InspectVault(); },
            () => ReadMemory(),
            () => Trims++,
            (t, m) => Toasts.Add((t, m)),
            () => { AgentStatusCalls++; return GetAgentStatus(); },
            () => StartAgent(),
            () => ReadLog(),
            a => Hotkeys[a],
            a => ActiveHotkeys[a],
            a => Hotkeys[a] = GlobalHotkeys.Default(a),
            a => Hotkeys[a] = new(0, GlobalHotkeys.DisabledVk),
            (a, mods, vk) => TryRebind(a, mods, vk),
            () => ReadStartWithWindows?.Invoke() ?? StartWithWindows,
            enabled =>
            {
                StartWithWindowsSet.Add(enabled);
                var r = SetStartWithWindows(enabled);
                StartWithWindows = r.Enabled;
                return r;
            },
            () => AgentWithWindows,
            enabled =>
            {
                AgentWithWindowsSet.Add(enabled);
                var r = SetAgentWithWindows(enabled);
                AgentWithWindows = r.Enabled;
                return r;
            },
            PostToUi: action => action()),
            version);
    }

    [Fact]
    public void Carregar_opcoes_nao_salva_e_alterar_salva()
    {
        var f = new Fake();
        var vm = f.Vm("3.2.0");
        Assert.Equal("Versão instalada: 3.2.0", vm.VersionText);

        vm.LoadOptions();
        Assert.True(vm.CloseToTray);
        Assert.True(vm.AutoCheckUpdates);
        Assert.False(vm.BetaUpdates);
        Assert.True(vm.AlertsEnabled);
        Assert.Empty(f.SavedOptions);

        vm.BetaUpdates = true;
        Assert.Single(f.SavedOptions);
        Assert.True(f.SavedOptions[0].BetaUpdates);
        Assert.True(f.SavedOptions[0].CloseToTray);
    }

    [Fact]
    public async Task Trocar_tema_e_procurar_atualizacao()
    {
        var f = new Fake();
        var vm = f.Vm();
        vm.SelectThemeCommand.Execute(ThemeModes.Obsidian);

        Assert.Equal(ThemeModes.Obsidian, vm.ThemeMode);
        Assert.True(vm.IsThemeObsidian);
        Assert.False(vm.IsThemeDark);
        Assert.False(vm.IsThemeSystem);
        Assert.False(vm.IsThemeLight);
        Assert.Equal(new[] { ThemeModes.Obsidian }, f.AppliedThemes);

        await vm.CheckUpdateCommand.ExecuteAsync(null);
        Assert.Equal(1, f.UpdateChecks);
    }

    [Fact]
    public async Task Exportar_backup_trata_cancelamento_sucesso_e_erro()
    {
        var f = new Fake { SaveBackupFile = _ => Task.FromResult<string?>(null) };
        var vm = f.Vm();

        await vm.ExportSettingsCommand.ExecuteAsync(null);
        Assert.Equal("", vm.BackupText);

        f.SaveBackupFile = _ => Task.FromResult<string?>("thg-backup.json");
        await vm.ExportSettingsCommand.ExecuteAsync(null);
        Assert.Equal("Exportado: thg-backup.json.", vm.BackupText);

        f.SaveBackupFile = _ => throw new IOException("disco protegido");
        await vm.ExportSettingsCommand.ExecuteAsync(null);
        Assert.Equal("Não deu para gravar o arquivo: disco protegido", vm.BackupText);
    }

    [Fact]
    public async Task Importar_backup_cobre_cancelamento_tamanho_erro_e_sucesso()
    {
        var f = new Fake();
        var vm = f.Vm();
        int imports = 0;
        f.ImportJson = _ => { imports++; return (4, null); };

        // Cancelado no seletor de arquivo
        await vm.ImportSettingsCommand.ExecuteAsync(null);
        Assert.Equal(0, f.ConfirmCalls);
        Assert.Equal(0, imports);

        // Arquivo maior que 4_000_000 caracteres
        f.OpenBackupFile = () => Task.FromResult<string?>(new string('a', 4_000_001));
        await vm.ImportSettingsCommand.ExecuteAsync(null);
        Assert.Equal("Arquivo grande demais para ser um backup do tHg.", vm.BackupText);
        Assert.Equal(0, f.ConfirmCalls);

        // Usuário recusa confirmação
        f.OpenBackupFile = () => Task.FromResult<string?>("{\"thgBackup\":1}");
        f.ConfirmResult = false;
        await vm.ImportSettingsCommand.ExecuteAsync(null);
        Assert.Equal(1, f.ConfirmCalls);
        Assert.Equal(0, imports);

        // Erro ao interpretar o backup
        f.ConfirmResult = true;
        f.ImportJson = _ => (0, "O arquivo não é um backup do tHg.");
        await vm.ImportSettingsCommand.ExecuteAsync(null);
        Assert.Equal("O arquivo não é um backup do tHg.", vm.BackupText);

        // Sucesso recarrega preferências e mostra resumo
        f.Options = new(false, false, true, false);
        f.Theme = ThemeModes.Light;
        f.ImportJson = _ => (4, null);
        await vm.ImportSettingsCommand.ExecuteAsync(null);
        Assert.Equal("4 preferência(s) importada(s). Atalhos novos valem depois de reabrir o app.", vm.BackupText);
        Assert.False(vm.CloseToTray);
        Assert.True(vm.IsThemeLight);

        // Falha de leitura
        f.OpenBackupFile = () => throw new UnauthorizedAccessException("acesso negado");
        await vm.ImportSettingsCommand.ExecuteAsync(null);
        Assert.Equal("Não deu para ler o arquivo: acesso negado", vm.BackupText);
    }

    [Fact]
    public async Task Diagnostico_trata_acesso_negado_e_compactacao_de_memoria()
    {
        var f = new Fake();
        var vm = f.Vm();

        await vm.RefreshDiagnosticsAsync();
        Assert.Contains("Chave mestra: ativa", vm.VaultText);
        Assert.Contains("Cifrados: 3", vm.VaultText);
        Assert.StartsWith("Memória UI: Agora 50 MB", vm.MemoryText);

        f.InspectVault = () => throw new UnauthorizedAccessException();
        await vm.RefreshDiagnosticsAsync();
        Assert.Equal("Cofre: AES-256-GCM + HKDF-SHA256 + DPAPI · Pasta protegida requer elevação", vm.VaultText);

        int memReads = 0;
        f.ReadMemory = () => memReads++ == 0 ? new(50, 80, 45, 36) : new(40, 80, 35, 18);
        vm.TrimHeapCommand.Execute(null);
        Assert.Equal(1, f.Trims);
        Assert.Single(f.Toasts);
        Assert.Equal(("Memória", "Memória compactada: 36 MB → 18 MB."), f.Toasts[0]);
    }

    [Fact]
    public async Task Agente_mostra_estado_e_inicia_quando_parado()
    {
        Assert.Contains("parado", SettingsViewModel.AgentStatusText(null));
        var elevado = new AgentStatusPayload(7, 1, 29, 4000, 1, 1, "3.1.3", Elevated: true);
        Assert.Contains("como administrador", SettingsViewModel.AgentStatusText(elevado));
        Assert.Contains("1 h 6 min", SettingsViewModel.AgentStatusText(elevado));
        Assert.Contains("sem administrador", SettingsViewModel.AgentStatusText(elevado with { Elevated = false }));

        var f = new Fake();
        var vm = f.Vm();
        Assert.Equal("Verificando o ThgAgent…", vm.AgentText);

        await vm.RefreshAgentStatusAsync();
        Assert.True(vm.ShowStartAgent);
        Assert.Contains("ThgAgent parado", vm.AgentText);

        // Falha ao iniciar
        f.StartAgent = () => Task.FromResult(false);
        await vm.StartAgentCommand.ExecuteAsync(null);
        Assert.False(vm.StartingAgent);
        Assert.Equal("Não foi possível iniciar o ThgAgent (arquivo ausente ou elevação recusada).", vm.AgentText);

        // Sucesso ao iniciar atualiza o estado e esconde o botão
        f.StartAgent = () => Task.FromResult(true);
        f.GetAgentStatus = () => Task.FromResult<AgentResponse?>(new AgentResponse(true, "ok", Status: elevado));
        await vm.StartAgentCommand.ExecuteAsync(null);
        Assert.False(vm.ShowStartAgent);
        Assert.Contains("ThgAgent v3.1.3 ativo", vm.AgentText);
    }

    [Fact]
    public void Atalhos_cobrem_ativo_desligado_conflito_rebind_e_captura()
    {
        var f = new Fake();
        f.Hotkeys[HotkeyAction.Boost] = new(0, GlobalHotkeys.DisabledVk);
        f.ActiveHotkeys[HotkeyAction.PurgeRam] = false;
        var vm = f.Vm();

        vm.RefreshHotkeys();
        var overlay = vm.Hotkeys.Single(r => r.Action == HotkeyAction.Overlay);
        var boost = vm.Hotkeys.Single(r => r.Action == HotkeyAction.Boost);
        var ram = vm.Hotkeys.Single(r => r.Action == HotkeyAction.PurgeRam);

        Assert.False(overlay.IsWarn);
        Assert.Equal("Ctrl + Shift + O", overlay.KeyText);
        Assert.Equal("Desligado", boost.KeyText);
        Assert.Equal("Desligado.", boost.HintText);
        Assert.False(boost.IsWarn);
        Assert.True(ram.IsWarn);
        Assert.Contains("já é usado por outro programa", ram.HintText);

        // Captura dispara evento e muda texto visual
        HotkeyAction? captured = null;
        vm.CaptureRequested += a => captured = a;
        overlay.CaptureCommand.Execute(null);
        Assert.Equal(HotkeyAction.Overlay, captured);
        Assert.Equal("Pressione o atalho…", overlay.KeyText);
        Assert.False(overlay.IsWarn);

        // Mensagem temporária de tecla inválida
        vm.SetHotkeyMessage(HotkeyAction.Overlay, "Tecla inválida.", warn: true);
        Assert.Equal("Tecla inválida.", overlay.HintText);
        Assert.True(overlay.IsWarn);

        // Rebind com conflito e depois com sucesso
        f.TryRebind = (_, _, _) => "Já está em uso por outro atalho.";
        vm.ApplyCapturedHotkey(HotkeyAction.Overlay, GlobalHotkeys.ModCtrl, 0x41);
        Assert.True(overlay.IsWarn);
        Assert.Equal("Já está em uso por outro atalho.", overlay.HintText);

        f.TryRebind = (a, mods, vk) => { f.Hotkeys[a] = new(mods, vk); return null; };
        vm.ApplyCapturedHotkey(HotkeyAction.Overlay, GlobalHotkeys.ModCtrl, 0x41);
        Assert.False(overlay.IsWarn);
        Assert.Equal("Ctrl + A", overlay.KeyText);
        Assert.Equal("Atalho salvo. Funciona dentro do jogo e com o tHg na bandeja.", overlay.HintText);

        // Desligar e voltar ao padrão
        overlay.DisableCommand.Execute(null);
        Assert.Equal("Desligado", overlay.KeyText);
        overlay.ResetCommand.Execute(null);
        Assert.Equal("Ctrl + Shift + O", overlay.KeyText);
    }

    [Fact]
    public async Task Registro_local_e_tick_de_10_segundos()
    {
        var f = new Fake { ReadLog = () => "2026-12-11 INFO [app] ok" };
        f.ReadMemory = () => new(50 + f.InspectVaultCalls, 80, 45, 24);
        var vm = f.Vm();

        vm.RefreshLogCommand.Execute(null);
        Assert.Equal("2026-12-11 INFO [app] ok", vm.LogText);

        f.ReadLog = () => throw new IOException("em uso");
        vm.RefreshLogCommand.Execute(null);
        Assert.Equal("Não foi possível ler o registro.", vm.LogText);

        var t0 = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.MemoryText))
                done.TrySetResult();
        };

        vm.Tick(t0);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(20);
        Assert.Equal(1, f.InspectVaultCalls);
        Assert.Equal(1, f.AgentStatusCalls);

        vm.Tick(t0.AddSeconds(5));
        await Task.Delay(20);
        Assert.Equal(1, f.InspectVaultCalls);
        Assert.Equal(1, f.AgentStatusCalls);

        done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Tick(t0.AddSeconds(10));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, f.InspectVaultCalls);
        Assert.Equal(2, f.AgentStatusCalls);
    }

    [Fact]
    public async Task Iniciar_com_Windows_le_o_estado_real_e_altera()
    {
        var f = new Fake { StartWithWindows = true };
        var vm = f.Vm();
        vm.LoadOptions();
        await vm.StartWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.StartWithWindows);
        Assert.False(vm.HasStartWithWindowsMessage);
        Assert.False(vm.StartWithWindowsBusy);

        vm.StartWithWindows = false;
        await vm.StartWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { false }, f.StartWithWindowsSet);
        Assert.False(vm.StartWithWindows);
        Assert.False(vm.HasStartWithWindowsMessage);
    }

    [Fact]
    public async Task Iniciar_com_Windows_mostra_mensagem_quando_o_windows_recusa()
    {
        var f = new Fake
        {
            StartWithWindows = true,
            SetStartWithWindows = _ => StartWithWindowsResult.Failure(true, StartWithWindows.LegacyTaskDeniedMessage),
        };
        var vm = f.Vm();
        vm.LoadOptions();
        await vm.StartWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));

        vm.StartWithWindows = false;
        await vm.StartWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { false }, f.StartWithWindowsSet);
        Assert.True(vm.StartWithWindows);
        Assert.True(vm.HasStartWithWindowsMessage);
        Assert.Contains("permissão", vm.StartWithWindowsMessage);
        Assert.Contains("schtasks /Delete /TN \"tHg Optimization\" /F", vm.StartWithWindowsMessage);
    }

    [Fact]
    public async Task Iniciar_o_agente_com_o_Windows_le_o_estado_real_e_altera()
    {
        var f = new Fake { AgentWithWindows = true };
        var vm = f.Vm();
        vm.LoadOptions();
        await vm.AgentWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.AgentWithWindows);
        Assert.False(vm.HasAgentWithWindowsMessage);
        Assert.False(vm.AgentWithWindowsBusy);

        vm.AgentWithWindows = false;
        await vm.AgentWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { false }, f.AgentWithWindowsSet);
        Assert.False(vm.AgentWithWindows);
        Assert.False(vm.HasAgentWithWindowsMessage);
    }

    [Fact]
    public async Task Iniciar_o_agente_com_o_Windows_mostra_mensagem_quando_o_windows_recusa()
    {
        var f = new Fake
        {
            AgentWithWindows = true,
            SetAgentWithWindows = _ => AgentWithWindowsResult.Failure(true,
                "Não foi possível alterar a opção \"Iniciar o agente com o Windows\": a janela de permissão do administrador (UAC) foi cancelada."),
        };
        var vm = f.Vm();
        vm.LoadOptions();
        await vm.AgentWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));

        vm.AgentWithWindows = false;
        await vm.AgentWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { false }, f.AgentWithWindowsSet);
        Assert.True(vm.AgentWithWindows);
        Assert.True(vm.HasAgentWithWindowsMessage);
        Assert.Contains("Não foi possível alterar", vm.AgentWithWindowsMessage);
        Assert.Contains("UAC", vm.AgentWithWindowsMessage);
    }

    [Fact]
    public async Task Iniciar_com_Windows_nao_chama_o_backend_na_thread_do_chamador()
    {
        int callerThread = Environment.CurrentManagedThreadId;
        int readThread = 0, setThread = 0;
        using var readEntered = new ManualResetEventSlim(false);
        using var readRelease = new ManualResetEventSlim(false);
        using var setEntered = new ManualResetEventSlim(false);
        using var setRelease = new ManualResetEventSlim(false);
        var f = new Fake
        {
            ReadStartWithWindows = () =>
            {
                readThread = Environment.CurrentManagedThreadId;
                readEntered.Set();
                readRelease.Wait(TimeSpan.FromSeconds(5));
                return false;
            },
            SetStartWithWindows = enabled =>
            {
                setThread = Environment.CurrentManagedThreadId;
                setEntered.Set();
                setRelease.Wait(TimeSpan.FromSeconds(5));
                return StartWithWindowsResult.Success(enabled);
            },
        };
        var vm = f.Vm();

        var sw = Stopwatch.StartNew();
        vm.LoadOptions();
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"LoadOptions bloqueou {sw.Elapsed.TotalMilliseconds:0} ms.");
        Assert.True(vm.StartWithWindowsBusy);
        Assert.True(readEntered.Wait(TimeSpan.FromSeconds(5)));
        Assert.NotEqual(callerThread, readThread);
        readRelease.Set();
        await vm.StartWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.StartWithWindowsBusy);
        Assert.False(vm.StartWithWindows);

        sw.Restart();
        vm.StartWithWindows = true;
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"A alteração bloqueou {sw.Elapsed.TotalMilliseconds:0} ms.");
        Assert.True(vm.StartWithWindowsBusy);
        Assert.True(setEntered.Wait(TimeSpan.FromSeconds(5)));
        Assert.NotEqual(callerThread, setThread);
        setRelease.Set();
        await vm.StartWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.StartWithWindowsBusy);
        Assert.True(vm.StartWithWindows);
        Assert.Equal(new[] { true }, f.StartWithWindowsSet);
    }

    [Fact]
    public async Task Iniciar_com_Windows_ignora_nova_alteracao_enquanto_ocupado()
    {
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var f = new Fake
        {
            StartWithWindows = false,
            SetStartWithWindows = enabled =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                return StartWithWindowsResult.Success(enabled);
            },
        };
        var vm = f.Vm();
        vm.LoadOptions();
        await vm.StartWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));

        vm.StartWithWindows = true;
        Assert.True(vm.StartWithWindowsBusy);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        vm.StartWithWindows = false;
        Assert.Single(f.StartWithWindowsSet);
        release.Set();
        await vm.StartWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.StartWithWindows);
        Assert.Single(f.StartWithWindowsSet);
    }

    [Fact]
    public async Task Iniciar_o_agente_com_o_Windows_nao_bloqueia_a_thread_do_chamador()
    {
        int callerThread = Environment.CurrentManagedThreadId;
        int setThread = 0;
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var f = new Fake
        {
            AgentWithWindows = true,
            SetAgentWithWindows = enabled =>
            {
                setThread = Environment.CurrentManagedThreadId;
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(5));
                return AgentWithWindowsResult.Success(enabled);
            },
        };
        var vm = f.Vm();
        vm.LoadOptions();
        await vm.AgentWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));

        vm.AgentWithWindows = false;
        Assert.True(vm.AgentWithWindowsBusy);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        Assert.NotEqual(callerThread, setThread);
        release.Set();
        await vm.AgentWithWindowsOperation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.AgentWithWindowsBusy);
        Assert.False(vm.AgentWithWindows);
    }

    [Fact]
    public void LoadAll_sem_atalhos_preserva_texto_de_captura()
    {
        var f = new Fake();
        var vm = f.Vm();
        vm.BeginCaptureVisual(HotkeyAction.Overlay);

        vm.LoadAll(includeHotkeys: false);

        var overlay = vm.Hotkeys.Single(r => r.Action == HotkeyAction.Overlay);
        Assert.Equal("Pressione o atalho…", overlay.KeyText);
    }
}
