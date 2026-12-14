using System.IO;
using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

public sealed class DisplayRefreshTests
{
    private sealed class SimMonitor
    {
        public string Device { get; init; } = "";
        public string Name { get; init; } = "";
        public bool Primary { get; init; }
        public int CurrentHz { get; set; }
        public int RegistryHz { get; set; }
        public int MaxHz { get; init; }
    }

    private sealed class FakeDisplayBackend : DisplayTuner.IDisplayBackend
    {
        public readonly List<SimMonitor> Monitors = new();
        public readonly List<(string Device, int Hz, bool PersistRegistry)> Calls = new();
        public Func<string, int, bool, (bool Ok, string Message)?>? InterceptSet;
        public bool SkipActualUpdateOnRevert;

        public List<DisplayState> List() =>
            Monitors.Select(m => new DisplayState(m.Device, m.Name, "GPU", m.Primary, 2560, 1440, m.CurrentHz, m.MaxHz))
                    .ToList();

        public int? ReadCurrentHz(string device) =>
            Monitors.FirstOrDefault(m => m.Device == device)?.CurrentHz;

        public int? ReadRegistryHz(string device) =>
            Monitors.FirstOrDefault(m => m.Device == device)?.RegistryHz;

        public (bool Ok, string Message) SetRefresh(string device, int hz, bool persistRegistry)
        {
            Calls.Add((device, hz, persistRegistry));
            if (InterceptSet?.Invoke(device, hz, persistRegistry) is { } custom)
                return custom;

            var m = Monitors.FirstOrDefault(x => x.Device == device);
            if (m == null) return (false, "Monitor não encontrado.");

            if (!SkipActualUpdateOnRevert || hz == m.MaxHz)
            {
                m.CurrentHz = hz;
                if (persistRegistry) m.RegistryHz = hz;
            }
            return (true, "");
        }
    }

    [Fact]
    public void L039_auditoria_nao_permite_mudanca_permanente_de_monitor_no_lote_silencioso()
    {
        var belowMax = new DisplayState(@"\\.\DISPLAY1", "Monitor 165", "GPU", true, 2560, 1440, 60, 165);
        var check = GamerAudit.CheckRefresh(belowMax);

        Assert.False(check.InTurbo);
        Assert.Null(check.AutoFix);
        Assert.NotNull(check.ConfirmAutoFix);
        Assert.NotEmpty(check.TurboSkip);
    }

    [Fact]
    public async Task L039_previa_de_15s_com_expiracao_reverte_e_recusa_na_volta_mantem_erro_visivel()
    {
        var m1 = new SimMonitor { Device = @"\\.\DISPLAY1", Name = "Principal", Primary = true, CurrentHz = 60, RegistryHz = 60, MaxHz = 165 };
        var m2 = new SimMonitor { Device = @"\\.\DISPLAY2", Name = "Secundario", Primary = false, CurrentHz = 60, RegistryHz = 60, MaxHz = 144 };
        var backend = new FakeDisplayBackend { Monitors = { m1, m2 } };
        var s = new AppSettings();
        var tp = new TestTimeProvider();

        // Caso 1: confirmação expira em 15 s (usuário não responde) -> aplica transitório, reverte, sem gravar registro nem backup.
        var hangingConfirm = new TaskCompletionSource<bool>();
        var previewTask = DisplayTuner.ApplyWithConfirmCoreAsync(
            m1.Device, m1.MaxHz, m1.CurrentHz, s, _ => hangingConfirm.Task, backend, tp, timeoutSeconds: 15);

        Assert.Equal(165, m1.CurrentHz);
        Assert.Equal(60, m1.RegistryHz);
        Assert.Equal(60, m2.CurrentHz);

        tp.Advance(TimeSpan.FromSeconds(15));
        var (okTimeout, msgTimeout) = await previewTask;

        Assert.False(okTimeout);
        Assert.Contains("revertida", msgTimeout);
        Assert.Contains("15 s", msgTimeout);
        Assert.Equal(60, m1.CurrentHz);
        Assert.Equal(60, m1.RegistryHz);
        Assert.False(s.TweakBackup.ContainsKey($"display.{m1.Device}"));

        // Caso 2: driver recusa voltar após expiração -> não anuncia reversão e mantém erro visível.
        backend.InterceptSet = (dev, hz, persist) =>
            dev == m1.Device && hz == 60 && !persist ? (false, "driver recusou") : null;
        var hangingConfirm2 = new TaskCompletionSource<bool>();
        var failRevertTask = DisplayTuner.ApplyWithConfirmCoreAsync(
            m1.Device, m1.MaxHz, 60, s, _ => hangingConfirm2.Task, backend, tp, timeoutSeconds: 15);
        tp.Advance(TimeSpan.FromSeconds(15));
        var (okFailRev, msgFailRev) = await failRevertTask;

        Assert.False(okFailRev);
        Assert.DoesNotContain("revertida", msgFailRev);
        Assert.Contains("Não foi possível voltar", msgFailRev);
        Assert.Contains("driver recusou", msgFailRev);

        // Caso 2b: driver retorna Ok=true na volta, mas releitura continua em 165 Hz -> acusa erro e não anuncia reversão.
        backend.InterceptSet = null;
        backend.SkipActualUpdateOnRevert = true;
        var hangingConfirm2b = new TaskCompletionSource<bool>();
        var failRereadTask = DisplayTuner.ApplyWithConfirmCoreAsync(
            m1.Device, m1.MaxHz, 60, s, _ => hangingConfirm2b.Task, backend, tp, timeoutSeconds: 15);
        tp.Advance(TimeSpan.FromSeconds(15));
        var (okFailReread, msgFailReread) = await failRereadTask;
        backend.SkipActualUpdateOnRevert = false;

        Assert.False(okFailReread);
        Assert.DoesNotContain("revertida", msgFailReread);
        Assert.Contains("Não foi possível voltar", msgFailReread);

        // Caso 3: usuário confirma -> grava backup antes do registro e persiste 144 Hz apenas no monitor 2.
        backend.InterceptSet = null;
        m1.CurrentHz = 60;
        var (okCommit, msgCommit) = await DisplayTuner.ApplyWithConfirmCoreAsync(
            m2.Device, m2.MaxHz, m2.CurrentHz, s, _ => Task.FromResult(true), backend, tp, timeoutSeconds: 15);
        Assert.True(okCommit, msgCommit);
        Assert.Equal(144, m2.CurrentHz);
        Assert.Equal(144, m2.RegistryHz);
        Assert.Equal("60", s.TweakBackup[$"display.{m2.Device}"]);
        Assert.Equal(60, m1.CurrentHz);
    }

    [Fact]
    public async Task L039_entrada_turbo_extras_e_auditoria_turbo_exigem_confirmacao_de_15s_e_ficam_fora_do_lote()
    {
        var m1 = new SimMonitor { Device = @"\\.\DISPLAY1", Name = "Monitor 165", Primary = true, CurrentHz = 60, RegistryHz = 60, MaxHz = 165 };
        var backend = new FakeDisplayBackend { Monitors = { m1 } };
        var s = new AppSettings();
        var tp = new TestTimeProvider();

        // Entrada 1: TurboExtrasViewModel (TURBO › Monitores) com expiração de 15 s
        var hangingExtra = new TaskCompletionSource<bool>();
        var extraVm = new TurboExtrasViewModel(s, new TurboExtrasServices(
            backend.List,
            _ => new VrrCapability(false, "", null, null),
            () => new List<DisplayExtras.HdrDisplay>(),
            _ => 0,
            (d, confirm) => DisplayTuner.ApplyWithConfirmCoreAsync(d.Device, d.MaxHz, d.CurrentHz, s, confirm, backend, tp, timeoutSeconds: 15),
            _ => hangingExtra.Task,
            () => Core.Performance.X3dGuardian.Evaluate(false, false, false, false),
            () => null,
            () => null,
            () => null,
            () => "",
            () => true));
        await extraVm.LoadAsync();
        var raiseTask = extraVm.RaiseHzCommand.ExecuteAsync(extraVm.Displays[0]);
        tp.Advance(TimeSpan.FromSeconds(15));
        await raiseTask;
        Assert.Contains("revertida", extraVm.DisplayText);
        Assert.Equal(60, m1.CurrentHz);
        Assert.Equal(60, m1.RegistryHz);

        // Entrada 2: AuditViewModel (Otimizar › TURBO › Auditoria)
        bool otherFixed = false;
        int saves = 0;
        var toasts = new List<string>();
        TaskCompletionSource<bool>? auditConfirmTcs = null;

        List<GamerCheck> RunAudit() => new()
        {
            GamerAudit.CheckRefresh(
                backend.List()[0],
                (dev, newHz, prevHz, st, confirm) =>
                    DisplayTuner.ApplyWithConfirmCoreAsync(dev, newHz, prevHz, st, confirm, backend, tp, timeoutSeconds: 15)),
            new GamerCheck
            {
                Id = "other", Title = "Outro ajuste", Found = "desligado", Level = CheckLevel.Warn,
                Fix = FixKind.Auto, AutoFix = _ => { otherFixed = true; return ""; },
            },
        };

        var auditVm = new AuditViewModel(
            new AuditServices(
                RunAudit,
                s,
                () => saves++,
                (title, _, _, _) =>
                {
                    if (title.Contains("taxa", StringComparison.OrdinalIgnoreCase))
                        return auditConfirmTcs!.Task;
                    return Task.FromResult(true);
                },
                (t, m) => toasts.Add(t + ": " + m)),
            "TURBO", "Auditoria TURBO", "Auditando…", security: false, canFix: true);

        await auditVm.Run();

        // Lote silencioso ("Aplicar correções TURBO") aplica o outro ajuste e NÃO toca no monitor.
        await auditVm.FixAllCommand.ExecuteAsync(null);
        Assert.True(otherFixed);
        Assert.Equal(60, m1.CurrentHz);
        Assert.Equal(60, m1.RegistryHz);

        // Clique individual no item do monitor abre prévia; se expirar em 15 s, reverte e não marca Aplicado.
        auditConfirmTcs = new TaskCompletionSource<bool>();
        var displayRow = auditVm.Rows.Single(r => r.Check.Id == $"display.{m1.Device}");
        var fixOneTask = displayRow.FixCommand.ExecuteAsync(null);
        tp.Advance(TimeSpan.FromSeconds(15));
        await fixOneTask;

        Assert.Equal(60, m1.CurrentHz);
        Assert.Equal(60, m1.RegistryHz);
        Assert.True(displayRow.FixEnabled);
        Assert.NotEqual("Aplicado", displayRow.FixText);
        Assert.Contains(toasts, t => t.Contains("revertida", StringComparison.OrdinalIgnoreCase));
        Assert.False(s.TweakBackup.ContainsKey($"display.{m1.Device}"));

        // Quando confirmado pelo usuário na auditoria, grava e aplica permanentemente.
        auditConfirmTcs = new TaskCompletionSource<bool>();
        auditConfirmTcs.SetResult(true);
        await displayRow.FixCommand.ExecuteAsync(null);
        Assert.Equal(165, m1.CurrentHz);
        Assert.Equal(165, m1.RegistryHz);
        Assert.Equal("Aplicado", displayRow.FixText);
        Assert.Equal("60", s.TweakBackup[$"display.{m1.Device}"]);
    }

    [Fact]
    public async Task L039_sessao_de_jogo_aplica_temporario_volta_ao_sair_e_recupera_apos_morte_no_meio()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thg-l039-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var vault = Infrastructure.CryptoVault.ForDirectory(dir, "S-1-5-21-l039");
            var m1 = new SimMonitor { Device = @"\\.\DISPLAY1", Name = "Principal", Primary = true, CurrentHz = 60, RegistryHz = 60, MaxHz = 165 };
            var m2 = new SimMonitor { Device = @"\\.\DISPLAY2", Name = "Secundario", Primary = false, CurrentHz = 60, RegistryHz = 60, MaxHz = 144 };
            var backend = new FakeDisplayBackend { Monitors = { m1, m2 } };

            var s = new AppSettings { AutoGameMode = true, GameModeMaxRefresh = true };
            var engine = new GameModeEngine(s, backend);
            string? lastNotify = null;
            engine.Notify += (_, msg) => lastNotify = msg;

            var done = new List<string>();
            engine.ApplySessionDisplayForTest(done);

            // Sessão de jogo aplica de forma TEMPORÁRIA (persistRegistry: false), nunca grava no Registro e nem em TweakBackup.
            Assert.Equal(165, m1.CurrentHz);
            Assert.Equal(144, m2.CurrentHz);
            Assert.Equal(60, m1.RegistryHz);
            Assert.Equal(60, m2.RegistryHz);
            Assert.DoesNotContain(backend.Calls, c => c.PersistRegistry);
            Assert.False(s.TweakBackup.ContainsKey($"display.{m1.Device}"));
            Assert.Equal(60, s.GameModePrevRefresh[m1.Device]);
            Assert.Equal(60, s.GameModePrevRefresh[m2.Device]);

            // Caso 1: falha na volta mantém pendência e exibe erro visível ao encerrar sessão.
            backend.InterceptSet = (dev, hz, _) => dev == m2.Device && hz == 60 ? (false, "painel ocupado") : null;
            engine.EndForTest();
            Assert.Equal(60, m1.CurrentHz);
            Assert.Equal(144, m2.CurrentHz);
            Assert.False(s.GameModePrevRefresh.ContainsKey(m1.Device));
            Assert.Equal(60, s.GameModePrevRefresh[m2.Device]);
            Assert.Contains("não voltou", lastNotify ?? "");
            Assert.DoesNotContain("Windows voltou ao normal", lastNotify ?? "");

            // Persistindo o estado pendente (simula queda do processo antes de concluir a volta de m2) e recarregando:
            backend.InterceptSet = null;
            s.SaveTo(dir, vault);
            var reloaded = AppSettings.LoadFrom(dir, vault);
            Assert.Equal(60, reloaded.GameModePrevRefresh[m2.Device]);

            // Nova instância do GameModeEngine detecta GameModePrevRefresh no arranque e devolve m2 para 60 Hz.
            using var recoveredEngine = new GameModeEngine(reloaded, backend);
            for (int i = 0; i < 40 && m2.CurrentHz != 60; i++)
                await Task.Delay(25);

            Assert.Equal(60, m2.CurrentHz);
            Assert.Equal(60, m2.RegistryHz);
            Assert.Empty(reloaded.GameModePrevRefresh);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
