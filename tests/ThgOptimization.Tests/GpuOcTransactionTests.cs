using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Oc;
using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Driver simulado: nada aqui chega à NVML.</summary>
public class GpuOcTransactionTests
{
    private sealed class SimGpu : IGpuTuningDevice
    {
        public uint Power = 200_000;
        public uint Clock = 1500;
        public uint? LockedCap;
        public int LockCode, ResetCode;
        /// <summary>Responde 0 e fica com este valor: é o caso de BIOS travada.</summary>
        public uint? SilentlyAppliesPower;
        public uint? ClockAfterLock;
        public bool ClockUnreadable, PowerUnreadable;
        public int PowerSets, Locks, Resets;
        public readonly List<uint> PowerWrites = new();

        public uint? PowerLimitMw() => PowerUnreadable ? null : Power;
        public int SetPowerLimitMw(uint mw)
        {
            PowerSets++;
            PowerWrites.Add(mw);
            Power = SilentlyAppliesPower is uint forced && PowerSets == 1 ? forced : mw;
            return 0;
        }
        public uint? ClockMhz() => ClockUnreadable ? null : ClockAfterLock ?? Clock;
        public int LockClocks(uint minMhz, uint maxMhz)
        {
            Locks++;
            if (LockCode != 0) return LockCode;
            LockedCap = maxMhz;
            return 0;
        }
        public int ResetClocks()
        {
            Resets++;
            if (ResetCode != 0) return ResetCode;
            LockedCap = null;
            return 0;
        }
    }

    private static readonly Action<TimeSpan> NoWait = _ => { };

    [Fact]
    public void Confirmed_change_reports_applied()
    {
        var gpu = new SimGpu();
        var r = GpuOcTransaction.Apply(gpu, 180_000, 1800, null, NoWait);
        Assert.True(r.Applied);
        Assert.Equal(180_000u, gpu.Power);
        Assert.Equal(1800u, gpu.LockedCap);
    }

    [Fact]
    public void Driver_that_accepts_but_ignores_the_power_limit_forces_rollback()
    {
        var gpu = new SimGpu { SilentlyAppliesPower = 150_000 };
        var r = GpuOcTransaction.Apply(gpu, 250_000, 1800, null, NoWait);
        Assert.False(r.Applied);
        Assert.True(r.Restored);
        Assert.Contains("aplicou 150 W", r.Message);
        Assert.Equal(200_000u, gpu.Power);
        Assert.Equal(0, gpu.Locks); // não chega a travar o clock
    }

    [Fact]
    public void Clock_above_the_cap_undoes_power_and_clock()
    {
        var gpu = new SimGpu { ClockAfterLock = 2100 };
        var r = GpuOcTransaction.Apply(gpu, 180_000, 1800, 1900, NoWait);
        Assert.False(r.Applied);
        Assert.True(r.Restored);
        Assert.Contains("2100 MHz", r.Message);
        Assert.Equal(200_000u, gpu.Power);
        Assert.Equal(1900u, gpu.LockedCap); // o teto anterior volta
    }

    [Fact]
    public void Clock_gets_time_to_fall_before_failing()
    {
        var gpu = new SimGpu { ClockAfterLock = 2100 };
        int waits = 0;
        var r = GpuOcTransaction.Apply(gpu, 180_000, 1800, null, _ => { if (++waits == 2) gpu.ClockAfterLock = 1750; });
        Assert.True(r.Applied);
        Assert.Equal(2, waits);
    }

    [Fact]
    public void Clock_inside_the_tolerance_passes()
    {
        var gpu = new SimGpu { ClockAfterLock = 1850 };
        Assert.True(GpuOcTransaction.Apply(gpu, 180_000, 1800, null, NoWait).Applied);
    }

    [Fact]
    public void Unreadable_clock_is_not_confirmation()
    {
        var gpu = new SimGpu { ClockUnreadable = true };
        var r = GpuOcTransaction.Apply(gpu, 180_000, 1800, null, NoWait);
        Assert.False(r.Applied);
        Assert.Equal(200_000u, gpu.Power);
    }

    [Fact]
    public void Unreadable_state_changes_nothing()
    {
        var gpu = new SimGpu { PowerUnreadable = true };
        var r = GpuOcTransaction.Apply(gpu, 180_000, 1800, null, NoWait);
        Assert.False(r.Applied);
        Assert.Equal(0, gpu.PowerSets);
        Assert.Equal(0, gpu.Locks);
    }

    [Fact]
    public void Refused_lock_restores_the_power_limit()
    {
        var gpu = new SimGpu { LockCode = 4 };
        var r = GpuOcTransaction.Apply(gpu, 180_000, 1800, null, NoWait);
        Assert.False(r.Applied);
        Assert.True(r.Restored);
        Assert.Equal(200_000u, gpu.Power);
    }

    [Fact]
    public void Failed_rollback_is_reported_honestly()
    {
        var gpu = new SimGpu { ClockAfterLock = 2100 };
        var failing = new FailsSecondPowerWrite(gpu);
        var r = GpuOcTransaction.Apply(failing, 180_000, 1800, null, NoWait);
        Assert.False(r.Applied);
        Assert.False(r.Restored);
        Assert.Contains("reinicie o PC", r.Message);
    }

    private sealed class FailsSecondPowerWrite : IGpuTuningDevice
    {
        private readonly SimGpu _gpu;
        private int _writes;
        public FailsSecondPowerWrite(SimGpu gpu) => _gpu = gpu;
        public uint? PowerLimitMw() => _gpu.PowerLimitMw();
        public int SetPowerLimitMw(uint mw) => ++_writes > 1 ? 999 : _gpu.SetPowerLimitMw(mw);
        public uint? ClockMhz() => _gpu.ClockMhz();
        public int LockClocks(uint minMhz, uint maxMhz) => _gpu.LockClocks(minMhz, maxMhz);
        public int ResetClocks() => _gpu.ResetClocks();
    }

    [Fact]
    public void Board_without_clock_lock_support_can_still_change_power()
    {
        var gpu = new SimGpu { ResetCode = 3 };
        var r = GpuOcTransaction.Apply(gpu, 180_000, null, null, NoWait);
        Assert.True(r.Applied);
        Assert.Equal(180_000u, gpu.Power);
    }

    [Fact]
    public void Removing_a_cap_of_ours_that_the_driver_refuses_is_a_failure()
    {
        var gpu = new SimGpu { ResetCode = 4, LockedCap = 1800 };
        var r = GpuOcTransaction.Apply(gpu, 180_000, null, 1800, NoWait);
        Assert.False(r.Applied);
        Assert.Equal(200_000u, gpu.Power);
    }

    private sealed class FullSimGpu : IGpuTuningInfo
    {
        public uint Power = 250_000;
        public uint Default = 250_000;
        public uint? Cap;
        public Queue<uint?> PowerReads = new();
        public int FailPowerWriteOnCall = -1;
        public int PowerWrites, Resets;

        public (uint Min, uint Max)? PowerConstraintsMw() => (150_000, 350_000);
        public uint? PowerDefaultMw() => Default;
        public uint? MaxClockMhz() => 2800;
        public double? TempC() => 55;
        public uint? PowerLimitMw() => PowerReads.Count > 0 ? PowerReads.Dequeue() : Power;
        public int SetPowerLimitMw(uint mw)
        {
            PowerWrites++;
            if (PowerWrites == FailPowerWriteOnCall) return 999;
            Power = mw;
            return 0;
        }
        public uint? ClockMhz() => Cap is uint c ? Math.Min(c, 1500) : 1500u;
        public int LockClocks(uint minMhz, uint maxMhz) { Cap = maxMhz; return 0; }
        public int ResetClocks() { Resets++; Cap = null; return 0; }
    }

    private static OcViewModel MakeOcVm(FullSimGpu gpu, Action save, TestTimeProvider time, AppSettings? settings = null, StressTester? tester = null)
    {
        var svc = new OcServices(
            () => gpu, () => null, "NVIDIA GeForce RTX 4070", "NVIDIA", "Ryzen 7",
            (_, _, _, _) => Task.FromResult(true), () => true, () => { }, () => { },
            () => new HardwareErrors(0, 0, null, null), () => ("ASUS", "B650"),
            () => new OcBackends(false, false, false, false, false),
            r => new GpuWorkerClient(r), () => (() => 0, null),
            new StressSensors(() => 50, () => 50, () => 80, () => 4000, () => ""),
            () => tester ?? new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time },
            _ => { }, TimeProvider: time);
        return new OcViewModel(settings ?? new AppSettings(), save, svc) { Wait = _ => { } };
    }

    [Fact]
    public async Task L002_primeira_leitura_nula_seguida_de_valida_nao_aplica_sem_prazo()
    {
        var time = new TestTimeProvider();
        var gpu = new FullSimGpu();
        using var vm = MakeOcVm(gpu, () => { }, time);

        // 1a tentativa: leitura na transação retorna null -> nada é alterado.
        gpu.PowerReads.Enqueue(null);
        vm.PowerW = 300;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(250_000u, gpu.Power);
        Assert.False(vm.HasPendingRevert);

        // 2a tentativa: leitura seguinte é válida (250 W) e confirmação lê 300 W -> aplica E arma prazo de 20 s.
        gpu.PowerReads.Enqueue(250_000);
        gpu.PowerReads.Enqueue(300_000);
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(300_000u, gpu.Power);
        Assert.True(vm.KeepVisible);
        Assert.True(vm.HasPendingRevert);
    }

    [Fact]
    public async Task L002_erro_ao_salvar_apos_aplicar_mantem_prazo_armado_e_reverte()
    {
        var time = new TestTimeProvider();
        var gpu = new FullSimGpu();
        var settings = new AppSettings
        {
            OcRiskAccepted = true,
            OcRiskHardwareId = OcRisk.HardwareId("NVIDIA", "NVIDIA GeForce RTX 4070"),
        };
        bool shouldThrow = false;
        using var vm = MakeOcVm(gpu, () => { if (shouldThrow) throw new IOException("disco cheio"); }, time, settings);

        shouldThrow = true;
        vm.PowerW = 300;
        await vm.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(300_000u, gpu.Power);
        Assert.True(vm.KeepVisible);
        Assert.True(vm.HasPendingRevert);

        shouldThrow = false;
        time.Advance(TimeSpan.FromSeconds(OcViewModel.KeepSeconds + 1));
        await vm.PendingRevertTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(250_000u, gpu.Power);
        Assert.False(vm.HasPendingRevert);
    }

    [Fact]
    public async Task L002_falha_ao_voltar_ou_releitura_nula_nao_anuncia_sucesso_e_preserva_pendencia()
    {
        var time = new TestTimeProvider();
        var gpu = new FullSimGpu { FailPowerWriteOnCall = 2 }; // 1a escrita = Apply (300W), 2a escrita = Revert (falha)
        using var vm = MakeOcVm(gpu, () => { }, time);

        vm.PowerW = 300;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(300_000u, gpu.Power);
        Assert.True(vm.HasPendingRevert);

        var r1 = await vm.RevertWithResultAsync();
        Assert.False(r1.Applied);
        Assert.DoesNotContain("Voltou ao ajuste anterior", vm.ResultText, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.HasPendingRevert);
        Assert.True(vm.KeepVisible);

        // 3a escrita grava 250 W, mas a releitura de confirmação retorna null: não deve limpar a pendência nem anunciar sucesso.
        gpu.PowerReads.Enqueue(300_000); // leitura inicial da transação de volta
        gpu.PowerReads.Enqueue(null);    // releitura falha
        var r2 = await vm.RevertWithResultAsync();
        Assert.False(r2.Applied);
        Assert.DoesNotContain("Voltou ao ajuste anterior", vm.ResultText, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.HasPendingRevert);

        // Nova tentativa com releitura confirmada finalmente limpa a pendência e anuncia a volta.
        var r3 = await vm.RevertWithResultAsync();
        Assert.True(r3.Applied);
        Assert.Contains("Voltou ao ajuste anterior", vm.ResultText);
        Assert.False(vm.HasPendingRevert);
        Assert.Equal(250_000u, gpu.Power);
    }

    [Fact]
    public async Task L013_falha_de_cpu_com_ajuste_externo_nao_redefine_gpu_e_exibe_aviso()
    {
        var time = new TestTimeProvider();
        // Ajuste prévio feito fora do tHg (310 W vs padrão 250 W).
        var gpu = new FullSimGpu { Power = 310_000, Default = 250_000 };
        using var tester = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time };
        using var vm = MakeOcVm(gpu, () => { }, time, tester: tester);

        vm.TargetIndex = 0; // CPU + RAM apenas
        vm.VerifyCommand.Execute(null);
        tester.InjectCpuError = true;
        for (int i = 0; i < 200 && tester.Running; i++) await Task.Delay(20);
        vm.Tick();

        Assert.Equal(310_000u, gpu.Power);
        Assert.Equal(0, gpu.PowerWrites);
        Assert.Equal(0, gpu.Resets);
        Assert.Contains("o ajuste de GPU feito fora do tHg foi mantido e deve ser conferido no programa que o aplicou", vm.VerdictText);
    }

    [Fact]
    public async Task L013_leitura_nula_de_energia_na_falha_de_cpu_e_tratada_como_desconhecida_sem_reset()
    {
        var time = new TestTimeProvider();
        var gpu = new FullSimGpu { Power = 310_000, Default = 250_000 };
        using var tester = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time };
        using var vm = MakeOcVm(gpu, () => { }, time, tester: tester);

        // Quando FinishVerify consultar PowerLimitMw, a leitura retorna null.
        gpu.PowerReads.Enqueue(null);

        vm.TargetIndex = 0; // CPU + RAM
        vm.VerifyCommand.Execute(null);
        tester.InjectCpuError = true;
        for (int i = 0; i < 200 && tester.Running; i++) await Task.Delay(20);
        vm.Tick();

        Assert.Equal(310_000u, gpu.Power);
        Assert.Equal(0, gpu.PowerWrites);
        Assert.Equal(0, gpu.Resets);
        Assert.DoesNotContain("Ajuste da GPU revertido", vm.VerdictText);
    }

    [Fact]
    public async Task L013_sessao_de_gpu_gerida_que_falha_exige_recuperacao_conferida_e_preserva_pendente_se_releitura_falhar()
    {
        var time = new TestTimeProvider();
        var gpu = new FullSimGpu { Power = 250_000, Default = 250_000 };
        var settings = new AppSettings
        {
            OcRiskAccepted = true,
            OcRiskHardwareId = OcRisk.HardwareId("NVIDIA", "NVIDIA GeForce RTX 4070"),
        };
        using var tester = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time };
        using var vm = MakeOcVm(gpu, () => { }, time, settings, tester: tester);

        // Aplica pelo próprio tHg (com transação pendente) e roda verificador incluindo GPU.
        vm.PowerW = 300;
        vm.CapIndex = 2;
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(300_000u, gpu.Power);
        Assert.True(vm.HasPendingRevert);

        // Na recuperação da falha, a releitura falha na primeira tentativa: não limpa o cap nem finge reversão confirmada.
        gpu.PowerReads.Enqueue(null);
        vm.TargetIndex = 2;
        vm.VerifyCommand.Execute(null);
        tester.InjectCpuError = true;
        for (int i = 0; i < 200 && tester.Running; i++) await Task.Delay(20);
        vm.Tick();

        Assert.Contains("Falha ao reverter ajuste da GPU", vm.VerdictText);
        Assert.Equal(2300u, settings.OcAppliedCapMhz);
        Assert.True(vm.HasPendingRevert);

        // Segunda verificação com releitura válida confirma o retorno ao padrão.
        using var tester2 = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time };
        using var vm2 = MakeOcVm(gpu, () => { }, time, settings, tester: tester2);
        vm2.TargetIndex = 2;
        vm2.VerifyCommand.Execute(null);
        tester2.InjectCpuError = true;
        for (int i = 0; i < 200 && tester2.Running; i++) await Task.Delay(20);
        vm2.Tick();

        Assert.Equal(250_000u, gpu.Power);
        Assert.Null(gpu.Cap);
        Assert.Null(settings.OcAppliedCapMhz);
        Assert.Contains("Ajuste da GPU revertido para segurança", vm2.VerdictText);
    }
}
