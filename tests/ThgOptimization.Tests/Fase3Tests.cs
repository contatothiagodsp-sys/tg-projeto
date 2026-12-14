#pragma warning disable THGOC001
using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Oc;
using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Fase 3: aba Overclock sem janela e sem hardware (placa NVIDIA simulada), teste de VRAM no protocolo do worker e guia da BIOS.</summary>
public class Fase3Tests
{
    private sealed class SimGpu : IGpuTuningInfo
    {
        public uint Power = 250_000, Default = 250_000;
        public uint? Cap;
        public int Resets;
        public (uint Min, uint Max)? PowerConstraintsMw() => (150_000, 350_000);
        public uint? PowerDefaultMw() => Default;
        public uint? MaxClockMhz() => 2800;
        public double? TempC() => 60;
        public uint? PowerLimitMw() => Power;
        public int SetPowerLimitMw(uint mw) { Power = mw; return 0; }
        public uint? ClockMhz() => Cap is uint c ? Math.Min(c, 1500) : 1500u;
        public int LockClocks(uint minMhz, uint maxMhz) { Cap = maxMhz; return 0; }
        public int ResetClocks() { Resets++; Cap = null; return 0; }
    }

    /// <summary>Provedor de offset simulado: o VM não sabe disso e passa pela tela inteira.</summary>
    private sealed class FakeOffset : IOverclockProvider
    {
        public int Value, Restores;
        public bool RestoreFails;
        public OcVendor Vendor => OcVendor.AmdGpu;
        public bool IsSimulated => true;
        public OcTelemetry ReadTelemetry() => new(60, null);
        public OcResult Apply(OcRequest r) { Value = r.Value; return new(OcStatus.Applied, $"Valor {r.Value} aplicado."); }
        public OcResult Restore()
        {
            Restores++;
            if (RestoreFails) return new(OcStatus.Failed, "driver não respondeu");
            Value = 0;
            return new(OcStatus.Restored, "Desfeito.");
        }
    }

    private sealed class Env
    {
        public readonly SimGpu Gpu = new();
        public FakeOffset? Offset;
        public bool BetaSet;
        public bool Admin = true, AcceptRisk = true;
        public int Confirms, Arms, Disarms, Saves;
        public readonly TestTimeProvider Time = new();

        public OcServices Services(bool nvidia = true) => new(
            () => nvidia ? Gpu : null, () => Offset, nvidia ? "NVIDIA GeForce RTX 4070" : "AMD Radeon RX 9070 XT", nvidia ? "NVIDIA" : "AMD", "AMD Ryzen 7 7800X3D",
            (_, _, _, _) => { Confirms++; return Task.FromResult(AcceptRisk); },
            () => Admin, () => Arms++, () => Disarms++,
            () => new HardwareErrors(0, 0, null, null), () => ("Gigabyte Technology Co., Ltd.", "B650 AORUS ELITE AX"),
            () => new OcBackends(false, false, false, false, false),
            r => new GpuWorkerClient(r), () => (null, null),
            new StressSensors(() => 50, () => 50, () => 80, () => 4000, () => ""), () => new StressTester(), on => BetaSet = on,
            TimeProvider: Time);

        public OcViewModel Vm(AppSettings s, bool nvidia = true) =>
            new(s, () => Saves++, Services(nvidia)) { Wait = _ => { } };
    }

    [Fact]
    public void Tela_le_a_placa_e_monta_as_opcoes_de_teto()
    {
        var e = new Env();
        var vm = e.Vm(new AppSettings());
        Assert.True(vm.HasNvidia);
        Assert.Equal(150, vm.PowerMinW);
        Assert.Equal(350, vm.PowerMaxW);
        Assert.Equal(250, vm.PowerW);
        Assert.Equal(new[] { "Sem teto", "Leve · 2500 MHz", "Equilibrado · 2300 MHz", "Econômico · 2000 MHz" }, vm.CapLabels);
        Assert.Contains("250 W", vm.GpuState);
        Assert.False(vm.HasOffset);
    }

    [Fact]
    public void Sem_nvidia_mostra_o_conselho_e_nao_oferece_ajuste()
    {
        var vm = new Env().Vm(new AppSettings(), nvidia: false);
        Assert.False(vm.HasNvidia);
        Assert.False(string.IsNullOrWhiteSpace(vm.GpuState));
    }

    [Fact]
    public async Task Aplicar_pede_o_aceite_uma_vez_e_volta_sozinho_sem_confirmacao()
    {
        var e = new Env();
        var s = new AppSettings();
        var vm = e.Vm(s);
        vm.PowerW = 300;
        vm.CapIndex = 2;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(1, e.Confirms);
        Assert.True(s.OcRiskAccepted);
        Assert.Equal(300_000u, e.Gpu.Power);
        Assert.Equal(2300u, e.Gpu.Cap);
        Assert.Equal(2300u, s.OcAppliedCapMhz);
        Assert.Equal(1, e.Arms);
        Assert.Equal(OcViewModel.KeepSeconds, vm.KeepCountdown);

        // Sem resposta: o relógio virtual passa do prazo sem precisar de Tick() e o ajuste anterior volta.
        e.Time.Advance(TimeSpan.FromSeconds(OcViewModel.KeepSeconds + 1));
        await vm.PendingRevertTask.WaitAsync(TimeSpan.FromSeconds(5));
        for (int i = 0; i < 100 && !(vm.Idle && e.Gpu.Power == 250_000); i++) await Task.Delay(20);
        Assert.Equal(250_000u, e.Gpu.Power);
        Assert.Null(e.Gpu.Cap);
        Assert.False(vm.KeepVisible);
        Assert.Equal(250, vm.PowerW);
        Assert.Equal(0, vm.CapIndex);

        // Segunda vez: aceite guardado, não pergunta de novo. Manter encerra a contagem.
        vm.PowerW = 300;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(1, e.Confirms);
        vm.KeepCommand.Execute(null);
        Assert.False(vm.KeepVisible);
        Assert.Equal(300_000u, e.Gpu.Power);
    }

    [Fact]
    public async Task L001_sair_aos_19s_sem_confirmar_desfaz_ajuste_pendente_no_dispose()
    {
        var e = new Env();
        var s = new AppSettings();
        var vm = e.Vm(s);
        vm.PowerW = 300;
        vm.CapIndex = 2;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(300_000u, e.Gpu.Power);
        Assert.True(vm.KeepVisible);

        e.Time.Advance(TimeSpan.FromSeconds(19));
        Assert.Equal(1, vm.KeepCountdown);
        vm.Dispose();

        Assert.Equal(250_000u, e.Gpu.Power);
        Assert.Null(e.Gpu.Cap);

        // Avançar depois do Dispose não dispara segunda reversão.
        int writesBefore = e.Gpu.Resets;
        e.Time.Advance(TimeSpan.FromSeconds(10));
        await vm.PendingRevertTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(writesBefore, e.Gpu.Resets);
    }

    [Fact]
    public async Task L001_confirmar_expirar_e_dispose_sao_serializados_com_no_maximo_uma_reversao()
    {
        var time = new TestTimeProvider();
        int reverts = 0;
        using var entered = new ManualResetEventSlim(false);
        using var hold = new ManualResetEventSlim(false);
        var session = new OcConfirmationSession(
            time,
            async _ =>
            {
                entered.Set();
                await Task.Run(() => hold.Wait(TimeSpan.FromSeconds(5)));
                Interlocked.Increment(ref reverts);
                return true;
            },
            _ => { });

        session.Arm(250_000, null, TimeSpan.FromSeconds(OcViewModel.KeepSeconds));
        time.Advance(TimeSpan.FromSeconds(OcViewModel.KeepSeconds));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));

        // Enquanto a reversão por expiração está em andamento, Confirm, RevertAsync e Dispose esperam serializados e não disparam segunda volta.
        var manualRevert = Task.Run(() => session.RevertAsync());
        var confirm = Task.Run(() => session.Confirm());
        var dispose = Task.Run(() => session.Dispose());
        await Task.Delay(40);
        Assert.False(confirm.IsCompleted);
        Assert.False(dispose.IsCompleted);

        hold.Set();
        await Task.WhenAll(session.PendingRevertTask, manualRevert, confirm, dispose).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, Volatile.Read(ref reverts));
        Assert.False(await confirm);
        Assert.False(await manualRevert);
        Assert.False(session.HasPending);
    }

    [Fact]
    public async Task Sem_admin_ou_sem_aceite_nada_e_gravado()
    {
        var e = new Env { Admin = false };
        var vm = e.Vm(new AppSettings());
        vm.PowerW = 300;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Contains("administrador", vm.ResultText);
        e.Admin = true;
        e.AcceptRisk = false;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(250_000u, e.Gpu.Power);
        Assert.Equal(0, e.Arms);
    }

    [Fact]
    public async Task Reset_volta_ao_padrao_e_desarma_o_vigia()
    {
        var e = new Env();
        var s = new AppSettings();
        var vm = e.Vm(s);
        vm.PowerW = 320; vm.CapIndex = 1;
        await vm.ApplyCommand.ExecuteAsync(null);
        vm.ResetCommand.Execute(null);
        Assert.Equal(250_000u, e.Gpu.Power);
        Assert.Null(e.Gpu.Cap);
        Assert.Null(s.OcAppliedCapMhz);
        Assert.Equal(1, e.Disarms);
        Assert.Equal(0, vm.CapIndex);
    }

    [Fact]
    public async Task Perfis_salvam_aplicam_e_o_automatico_respeita_o_vigia()
    {
        var e = new Env();
        var s = new AppSettings();
        var vm = e.Vm(s);
        vm.PowerW = 280; vm.CapIndex = 3;
        vm.SaveProfileCommand.Execute("1");
        Assert.Equal(new OcProfile(280, 2000), s.OcProfiles[0]);
        Assert.Contains("1: 280 W · 2000 MHz", vm.ProfilesText);
        await vm.LoadProfileCommand.ExecuteAsync("1");
        Assert.Equal(280_000u, e.Gpu.Power);
        Assert.Equal(2000u, e.Gpu.Cap);

        vm.AutoProfile = true;
        Assert.Equal(0, s.OcAutoProfile);
        string id = OcRisk.HardwareId("NVIDIA", "NVIDIA GeForce RTX 4070");
        var fresh = new SimGpu();
        Assert.Contains("travou", OcViewModel.AutoApply(s, fresh, id, () => "o PC travou depois do último ajuste.", () => { }, () => { })!);
        Assert.Equal(-1, s.OcAutoProfile);
        Assert.Equal(250_000u, fresh.Power);

        s.OcAutoProfile = 0;
        int arms = 0;
        OcViewModel.AutoApply(s, fresh, id, () => null, () => arms++, () => { });
        Assert.Equal(280_000u, fresh.Power);
        Assert.Equal(1, arms);
        Assert.Contains("aceito de novo", OcViewModel.AutoApply(s, fresh, OcRisk.HardwareId("NVIDIA", "Outra placa"), () => null, () => { }, () => { })!);
    }

    [Fact]
    public async Task Leituras_lentas_preenchem_erros_e_guia()
    {
        var vm = new Env().Vm(new AppSettings());
        await vm.LoadSlowAsync();
        Assert.Contains("Nenhum erro", vm.ErrorsText);
        Assert.Contains("GIGABYTE", vm.GuideText);
        Assert.Contains("Curve Optimizer", vm.GuideText);
    }

    [Fact]
    public async Task Beta_do_offset_pede_aviso_e_desfaz_antes_de_travar()
    {
        var e = new Env { Offset = new FakeOffset() };
        var s = new AppSettings();
        using var vm = e.Vm(s, nvidia: false);
        Assert.True(vm.HasOffset);
        Assert.False(vm.OffsetBeta);
        Assert.Contains("Travado", vm.OffsetText);

        // Travado: aplicar não chega ao provedor.
        vm.OffsetMhz = 60;
        await vm.ApplyOffsetCommand.ExecuteAsync(null);
        Assert.Equal(0, e.Offset.Value);

        // Ligar: aceite de risco + aviso do beta. Recusar o aviso não liga.
        e.AcceptRisk = false;
        await vm.ToggleOffsetBetaCommand.ExecuteAsync(null);
        Assert.False(vm.OffsetBeta);
        e.AcceptRisk = true;
        await vm.ToggleOffsetBetaCommand.ExecuteAsync(null);
        Assert.True(vm.OffsetBeta);
        Assert.True(s.OcGpuOffsetBeta);
        Assert.True(e.BetaSet);

        await vm.ApplyOffsetCommand.ExecuteAsync(null);
        Assert.Equal(60, e.Offset.Value);
        Assert.True(vm.OffsetConfirmVisible);

        // Desligar com a volta falhando: continua ligado, para dar para desfazer depois.
        e.Offset.RestoreFails = true;
        await vm.ToggleOffsetBetaCommand.ExecuteAsync(null);
        Assert.True(vm.OffsetBeta);
        Assert.Contains("continua ligado", vm.OffsetText);

        e.Offset.RestoreFails = false;
        await vm.ToggleOffsetBetaCommand.ExecuteAsync(null);
        Assert.False(vm.OffsetBeta);
        Assert.False(s.OcGpuOffsetBeta);
        Assert.False(e.BetaSet);
        Assert.Equal(0, e.Offset.Value);

        // Ao abrir de novo, o beta vem dos settings.
        s.OcGpuOffsetBeta = true;
        using var again = e.Vm(s, nvidia: false);
        Assert.True(again.OffsetBeta);
        Assert.True(e.BetaSet);
    }

    [Fact]
    public void Guia_da_bios_segue_a_placa_e_a_cpu()
    {
        Assert.Contains(OcBiosGuide.Steps("ASUSTeK COMPUTER INC.", "Ryzen 5 7600"), s => s.Where.Contains("AI Tweaker"));
        Assert.Contains(OcBiosGuide.Steps("Micro-Star International", "Ryzen 5 7600"), s => s.Where.StartsWith("OC →"));
        var intel = OcBiosGuide.Steps("Gigabyte", "Intel Core i7-14700K");
        Assert.Contains(intel, s => s.Text.Contains("0x12B"));
        Assert.DoesNotContain(intel, s => s.Title.Contains("PBO"));
    }

    [Fact]
    public void Opcoes_de_teto_incluem_o_teto_em_uso_e_ignoram_clock_estranho()
    {
        Assert.Single(OcClockState.Choices(800, null));
        var list = OcClockState.Choices(2800, 2100);
        Assert.Equal(5, list.Count);
        Assert.Equal(2100u, list[^1].Cap);
        Assert.Equal(4, OcClockState.Choices(2800, 2300).Count);
    }

    [Fact]
    public void Worker_de_vram_conversa_pelo_mesmo_protocolo()
    {
        var req = new GpuWorkerRequest(GpuWorkerRequest.Vram, Seconds: 120, Adapter: "RX 9070", VramPercent: 55);
        Assert.Equal(req, GpuWorkerRequest.Parse(req.ToArgs()));
        Assert.Equal(90, GpuWorkerRequest.Parse(new[] { "--bench-worker", "vram", "--pct", "99" })!.VramPercent);

        var c = new GpuWorkerClient(req);
        c.Feed(new GpuWorkerMessage("status", Progress: 0.5, Errors: 0, TestedGb: 6.25).Format());
        Assert.Null(c.Failure);
        Assert.StartsWith("VRAM 6", c.Status);
        c.Feed(new GpuWorkerMessage("status", Progress: 0.6, Errors: 3, TestedGb: 6.25).Format());
        Assert.Equal(3, c.Errors);
        Assert.Contains("3 erro(s) na memória de vídeo", c.Failure);
    }
}
