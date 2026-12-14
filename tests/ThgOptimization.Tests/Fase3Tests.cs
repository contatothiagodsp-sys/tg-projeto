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

    private sealed class FakeVramOps : VramTest.IVramPassOps
    {
        public Action? OnFillChunk, OnBetweenStages, OnCheckChunk;
        public uint NextErrors;
        public void BeginFill() { }
        public void FillChunk(int chunkIndex, uint seed, bool invert) => OnFillChunk?.Invoke();
        public void BeginCheck() => OnBetweenStages?.Invoke();
        public void CheckChunk(int chunkIndex, uint seed, bool invert) => OnCheckChunk?.Invoke();
        public uint EndPassAndReadErrors() => NextErrors;
    }

    [Theory]
    [InlineData("fill", 0, 0.0)]
    [InlineData("between", 0, 0.0)]
    [InlineData("lastcheck", 0, 0.25)] // 2 de 3 blocos verificados (último pendente): 0 passadas
    [InlineData("after1pass", 1, 0.375)]
    public void L068_cancelamento_de_vram_nao_conta_passada_incompleta(string stage, int expectedPasses, double expectedVerifiedGb)
    {
        var time = new TestTimeProvider();
        using var cts = new CancellationTokenSource();
        var test = new VramTest { Duration = TimeSpan.FromMinutes(10) };
        int fillCalls = 0, checkCalls = 0;
        var ops = new FakeVramOps
        {
            OnFillChunk = () =>
            {
                fillCalls++;
                if (stage == "fill" && fillCalls == 2) cts.Cancel();
                if (stage == "after1pass" && fillCalls == 4) cts.Cancel();
            },
            OnBetweenStages = () =>
            {
                if (stage == "between") cts.Cancel();
            },
            OnCheckChunk = () =>
            {
                checkCalls++;
                if (stage == "lastcheck" && checkCalls == 3) cts.Cancel(); // 3º bloco pendente
            }
        };

        test.RunPassLoop(chunkCount: 3, ops, cts.Token, timeProvider: time);

        Assert.True(test.Cancelled);
        Assert.Equal(3 * 128 / 1024.0, test.ReservedGb);
        Assert.Equal(expectedPasses, test.Passes);
        Assert.Equal(expectedVerifiedGb, test.VerifiedGb, 3);

        var (code, msg) = BenchWorker.BuildVramFinalOutcome(test, cts.IsCancellationRequested, 1.0);
        Assert.Equal(0, code);
        Assert.Equal("cancelled", msg.Kind);
        Assert.Equal(expectedPasses, msg.Passes);
    }

    [Fact]
    public async Task L068_erro_detectado_permanece_visivel_na_ui_mesmo_ao_cancelar()
    {
        var time = new TestTimeProvider();
        var test = new VramTest { Duration = TimeSpan.FromMinutes(10) };
        using var cts = new CancellationTokenSource();
        int checkCalls = 0;
        var ops = new FakeVramOps
        {
            NextErrors = 2,
            OnCheckChunk = () =>
            {
                checkCalls++;
                if (checkCalls == 3) cts.Cancel();
            }
        };
        test.RunPassLoop(chunkCount: 3, ops, cts.Token, timeProvider: time);
        Assert.Equal(0, test.Passes);
        Assert.Equal(2, test.Errors);
        var (code, errMsg) = BenchWorker.BuildVramFinalOutcome(test, true, 1.0);
        Assert.Equal(1, code);
        Assert.Equal("error", errMsg.Kind);
        Assert.Equal(2, errMsg.Errors);

        // Na UI (OcViewModel): ao parar após um erro já recebido, REPROVADO prevalece; sem erro, mostra parada.
        var req = new GpuWorkerRequest(GpuWorkerRequest.Vram, Seconds: 120);
        var clientWithErr = new GpuWorkerClient(req);
        clientWithErr.Feed(new GpuWorkerMessage("status", Progress: 0.2, Errors: 2, TestedGb: 4.0, VerifiedGb: 2.0).Format());
        Assert.Contains("2 erro(s)", clientWithErr.Failure);

        var clientCancelled = new GpuWorkerClient(req);
        clientCancelled.Feed(new GpuWorkerMessage("cancelled", TestedGb: 4.0, VerifiedGb: 0, Passes: 0).Format());
        Assert.True(clientCancelled.Cancelled);
        Assert.Null(clientCancelled.Result);

        // Teste fim-a-fim no OcViewModel com script que fica esperando "stop".
        string script = Path.Combine(Path.GetTempPath(), $"thg-vram-{Guid.NewGuid():N}.cmd");
        await File.WriteAllTextAsync(script, "@echo off\r\necho THG {\"kind\":\"status\",\"progress\":0.3,\"errors\":0,\"testedGb\":4.0}\r\nset /p x=\r\n");
        try
        {
            var e = new Env();
            var svc = e.Services() with
            {
                GpuWorker = r => new GpuWorkerClient(r, Path.Combine(Environment.SystemDirectory, "cmd.exe"), new[] { "/c", script }),
            };
            using var vm = new OcViewModel(new AppSettings(), () => { }, svc);
            vm.VramCommand.Execute(null);
            for (int i = 0; i < 100 && !vm.VramRunning; i++) await Task.Delay(20);
            Assert.True(vm.VramRunning);

            vm.VramCommand.Execute(null); // Parar pelo usuário
            Assert.False(vm.VramRunning);
            Assert.Equal("Parado pelo usuário.", vm.VramText);

            // Quando o worker já detectou erro antes da parada, REPROVADO permanece visível mesmo ao parar.
            string scriptErr = Path.Combine(Path.GetTempPath(), $"thg-vram-err-{Guid.NewGuid():N}.cmd");
            try
            {
                await File.WriteAllTextAsync(scriptErr, "@echo off\r\necho THG {\"kind\":\"status\",\"progress\":0.3,\"errors\":2,\"testedGb\":4.0,\"verifiedGb\":1.5}\r\nset /p x=\r\n");
                GpuWorkerClient? errClient = null;
                var svcErr = e.Services() with
                {
                    GpuWorker = r => errClient = new GpuWorkerClient(r, Path.Combine(Environment.SystemDirectory, "cmd.exe"), new[] { "/c", scriptErr }),
                };
                using var vmErr = new OcViewModel(new AppSettings(), () => { }, svcErr);
                vmErr.VramCommand.Execute(null);
                for (int i = 0; i < 100 && (errClient?.Errors ?? 0) == 0; i++) await Task.Delay(20);
                Assert.Equal(2, errClient!.Errors);

                vmErr.VramCommand.Execute(null); // usuário pede Parar depois de já haver erro
                Assert.False(vmErr.VramRunning);
                Assert.StartsWith("REPROVADO: 2 erro(s)", vmErr.VramText);
            }
            finally
            {
                try { File.Delete(scriptErr); } catch { }
            }
        }
        finally
        {
            try { File.Delete(script); } catch { }
        }
    }
}
