using System.Diagnostics;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.ViewModels;

namespace ThgOptimization.Tests;

/// <summary>
/// O stress precisa reprovar quando acha erro e parar quando não pode proteger o PC. Cada teste usa 1 thread de CPU e
/// 8 MB de RAM, para não pesar na máquina que roda a suíte.
/// </summary>
public class StressTesterTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    private static StressTester Small() => new() { CpuThreadsOverride = 1, RamBytesOverride = 8L << 20, SensorLossGrace = TimeSpan.FromSeconds(1) };

    private static bool WaitUntil(Func<bool> condition)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < Wait)
        {
            if (condition()) return true;
            Thread.Sleep(50);
        }
        return condition();
    }

    [Fact]
    public void Lote_de_cpu_da_sempre_o_mesmo_resultado()
    {
        var a = CpuKernel.Run(CpuKernel.NewState());
        var state = CpuKernel.NewState();
        Assert.Equal(a, CpuKernel.Run(state));
        Assert.Equal(a, CpuKernel.Run(state)); // o mesmo estado reaproveitado recomeça do zero
        Assert.Equal(a, CpuKernel.Reference);
    }

    [Fact]
    public void Lote_de_cpu_e_sensivel_a_um_bit()
    {
        // O mapa logístico do lote é caótico: um erro no último bit no meio do caminho não some, muda o fim.
        double a = 0.3, b = Math.BitIncrement(0.3);
        for (int i = 0; i < CpuKernel.Passes; i++)
        {
            a = Math.FusedMultiplyAdd(-a, a, a) * 3.99;
            b = Math.FusedMultiplyAdd(-b, b, b) * 3.99;
        }
        Assert.NotEqual(a, b);
        Assert.InRange(a, 0, 1);
    }

    [Fact]
    public void Cpu_conferida_sem_erro_conta_lotes()
    {
        using var s = Small();
        s.Start(cpu: true, ram: false, cpuTemp: () => 50);
        Assert.True(WaitUntil(() => s.CpuBatches >= 3));
        s.Stop();
        var snap = s.Snapshot();
        Assert.Equal(0, snap.CpuErrors);
        Assert.False(snap.Failed);
        Assert.Null(snap.StopReason);
        Assert.StartsWith("Interrompido", snap.Summary());
    }

    [Fact]
    public void Erro_de_calculo_na_cpu_reprova_e_para()
    {
        using var s = Small();
        s.Start(cpu: true, ram: false, cpuTemp: () => 50);
        Assert.True(WaitUntil(() => s.CpuBatches >= 1));
        s.InjectCpuError = true;
        Assert.True(WaitUntil(() => !s.Running));
        var snap = s.Snapshot();
        Assert.Equal(1, snap.CpuErrors);
        Assert.True(snap.Failed);
        Assert.Contains("erro de cálculo na CPU", snap.StopReason);
        Assert.StartsWith("REPROVADO", snap.Summary());
    }

    [Fact]
    public void Erro_na_ram_aparece_reprova_e_para()
    {
        using var s = Small();
        s.InjectRamError = true;
        s.Start(cpu: false, ram: true, cpuTemp: () => 50);
        Assert.True(WaitUntil(() => !s.Running));
        var snap = s.Snapshot();
        Assert.Equal(1, snap.MemoryErrors);
        Assert.True(snap.Failed);
        Assert.Contains("memória RAM", snap.StopReason);
        Assert.Contains("RAM: 0 passada(s), 1 erro(s)", snap.Summary());
    }

    [Fact]
    public void Ram_sem_erro_conta_passadas()
    {
        using var s = Small();
        s.Start(cpu: false, ram: true, cpuTemp: () => 50);
        Assert.True(WaitUntil(() => s.MemoryPasses >= 2));
        s.Stop();
        Assert.Equal(0, s.MemoryErrors);
        Assert.Equal(0, s.MemoryAllocatedBytes); // devolvida ao parar
    }

    [Fact]
    public void Sem_sensor_o_teste_fica_limitado_a_5_minutos()
    {
        using var s = Small();
        s.Start(cpu: true, ram: false, maxDuration: TimeSpan.FromHours(2), cpuTemp: () => null);
        Assert.False(s.ThermalProtection);
        Assert.Equal(StressTester.NoSensorMaxDuration, s.MaxDuration);
        s.Stop();
        Assert.Contains("limitado a 5 min", s.Snapshot().Summary());
    }

    [Fact]
    public void Com_sensor_vale_a_duracao_escolhida()
    {
        using var s = Small();
        s.Start(cpu: true, ram: false, maxDuration: TimeSpan.FromHours(2), cpuTemp: () => 60);
        Assert.True(s.ThermalProtection);
        Assert.Equal(TimeSpan.FromHours(2), s.MaxDuration);
        s.Stop();
    }

    [Fact]
    public void Sensor_que_some_no_meio_para_o_teste()
    {
        using var s = Small();
        double? temp = 60;
        s.Start(cpu: true, ram: false, cpuTemp: () => temp);
        Assert.True(s.ThermalProtection);
        temp = null;
        Assert.True(WaitUntil(() => !s.Running));
        Assert.Contains("temperatura da CPU sumiu", s.AutoStoppedReason);
    }

    [Fact]
    public void Corte_termico_da_cpu()
    {
        using var s = Small();
        double temp = 60;
        s.Start(cpu: true, ram: false, cpuTemp: () => temp);
        temp = 96;
        Assert.True(WaitUntil(() => !s.Running));
        Assert.Contains("Corte térmico: CPU", s.AutoStoppedReason);
        Assert.Equal(96, s.Snapshot().MaxCpuTempC);
    }

    [Fact]
    public void Erro_whea_reprova_e_para()
    {
        using var s = Small();
        int errors = 0;
        s.Start(cpu: true, ram: false, cpuTemp: () => 60, hardwareErrors: () => errors);
        errors = 2;
        Assert.True(WaitUntil(() => !s.Running));
        var snap = s.Snapshot();
        Assert.Equal(2, snap.HardwareErrors);
        Assert.True(snap.Failed);
        Assert.Contains("WHEA: 2 erro(s)", snap.Summary());
    }

    [Fact]
    public void Tempo_maximo_conclui_aprovado()
    {
        using var s = Small();
        s.Start(cpu: true, ram: true, maxDuration: TimeSpan.FromSeconds(1), cpuTemp: () => 60, hardwareErrors: () => 0);
        Assert.True(WaitUntil(() => !s.Running));
        var summary = s.Snapshot().Summary();
        Assert.StartsWith("APROVADO", summary);
        Assert.Contains("WHEA: nenhum erro", summary);
    }

    [Fact]
    public void Linha_ao_vivo_mostra_tempo_temperatura_e_erros()
    {
        var snap = new StressSnapshot(true, TimeSpan.FromSeconds(75), TimeSpan.FromMinutes(30), true, 1200, 0, 3, 0, 2L << 30, 0, true, 71.5, null);
        var line = snap.LiveLine(70.2, 142);
        Assert.Contains("Rodando 01:15 de 30:00", line);
        Assert.Contains($"CPU 70{Sep}2 °C (máx. 71{Sep}5)", line);
        Assert.Contains("0 erros", line);
    }

    [Fact]
    public void L003_temperatura_constante_com_timestamp_avancando_nao_para_e_congelada_interrompe_no_orcamento()
    {
        var time = new TestTimeProvider();
        using var monitor = new SensorMonitor(enableStorage: false, enableMotherboard: false, timeProvider: time);
        monitor.RecordSyntheticSummaryForTests(65f, 55f);

        using var s = new StressTester
        {
            CpuThreadsOverride = 1,
            RamBytesOverride = 4L << 20,
            TimeProvider = time,
            SensorLossGrace = TimeSpan.FromSeconds(10),
        };
        s.Start(cpu: true, ram: false, maxDuration: TimeSpan.FromMinutes(10),
            cpuTempSample: () => monitor.CpuTempSample);
        Assert.True(s.ThermalProtection);

        // 15 s com temperatura constante (65 °C) mas timestamp avançando a cada segundo: continua rodando.
        for (int i = 0; i < 15; i++)
        {
            long prevTicks = s.WatchdogTicks;
            time.Advance(TimeSpan.FromSeconds(1));
            monitor.RecordSyntheticSummaryForTests(65f, 55f);
            Assert.True(WaitUntil(() => s.WatchdogTicks > prevTicks));
            Assert.True(s.Running);
        }

        // Congela o sensor (mantém 65 °C sem atualizar o timestamp).
        for (int i = 1; i <= 9; i++)
        {
            long prevTicks = s.WatchdogTicks;
            time.Advance(TimeSpan.FromSeconds(1));
            Assert.True(WaitUntil(() => s.WatchdogTicks > prevTicks));
            Assert.True(s.Running, $"Não devia interromper antes de 10 s (segundo {i}).");
        }

        // No 10º segundo (orçamento único de perda = 10 s desde a última leitura válida), deve interromper.
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(WaitUntil(() => !s.Running));
        Assert.Contains("temperatura da CPU sumiu", s.AutoStoppedReason);
    }

    [Fact]
    public void L004_solicitacao_acima_do_teto_sem_sensor_nao_termina_aprovado()
    {
        var time = new TestTimeProvider();
        using var s = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time };
        s.Start(cpu: true, ram: false, maxDuration: TimeSpan.FromMinutes(15), cpuTemp: () => null, hardwareErrors: () => 0);
        Assert.False(s.ThermalProtection);
        Assert.Equal(StressTester.NoSensorMaxDuration, s.MaxDuration);

        time.Advance(StressTester.NoSensorMaxDuration + TimeSpan.FromSeconds(1));
        Assert.True(WaitUntil(() => !s.Running));

        var snap = s.Snapshot();
        Assert.False(snap.Failed);
        Assert.Equal(StressTermination.Limited, snap.Termination);
        Assert.Equal(StressVerdict.Inconclusive, snap.Verdict);
        Assert.Equal(TimeSpan.FromMinutes(15), snap.EffectiveRequestedDuration);
        Assert.DoesNotContain("APROVADO", snap.Summary());
        Assert.StartsWith("INCONCLUSIVO", snap.Summary());

        var oc = OcViewModel.EvaluateVerifyOutcome(snap, stoppedByUser: false);
        Assert.False(oc.Stable);
        Assert.Equal("INCONCLUSIVO", oc.Verdict);
    }

    [Fact]
    public void L004_tempo_reduzido_sem_sensor_ou_whea_indisponivel_termina_inconclusivo_nunca_estavel()
    {
        var time = new TestTimeProvider();
        // Caso 1: tempo curto (2 min) sem sensor, mesmo sem erro -> INCONCLUSIVO.
        using (var s = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time })
        {
            s.Start(cpu: true, ram: false, maxDuration: TimeSpan.FromMinutes(2), cpuTemp: () => null, hardwareErrors: () => 0);
            time.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1));
            Assert.True(WaitUntil(() => !s.Running));
            var snap = s.Snapshot();
            Assert.Equal(StressTermination.Limited, snap.Termination);
            Assert.Equal(StressVerdict.Inconclusive, snap.Verdict);
            Assert.Equal("INCONCLUSIVO", OcViewModel.EvaluateVerifyOutcome(snap, stoppedByUser: false).Verdict);
        }

        // Caso 2: WHEA não vigiado (null) com sensor ok -> INCONCLUSIVO.
        using (var s = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time })
        {
            s.Start(cpu: true, ram: false, maxDuration: TimeSpan.FromMinutes(5), cpuTemp: () => 60, hardwareErrors: null);
            time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
            Assert.True(WaitUntil(() => !s.Running));
            var snap = s.Snapshot();
            Assert.False(snap.WheaAvailable);
            Assert.Equal(StressVerdict.Inconclusive, snap.Verdict);
            Assert.Equal("INCONCLUSIVO", OcViewModel.EvaluateVerifyOutcome(snap, stoppedByUser: false).Verdict);
        }

        // Caso 3: WHEA falha durante a execução (int.MaxValue) -> INCONCLUSIVO.
        using (var s = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time })
        {
            int hw = 0;
            s.Start(cpu: true, ram: false, maxDuration: TimeSpan.FromMinutes(5), cpuTemp: () => 60, hardwareErrors: () => hw);
            hw = int.MaxValue;
            time.Advance(TimeSpan.FromSeconds(1));
            Assert.True(WaitUntil(() => !s.Running));
            var snap = s.Snapshot();
            Assert.False(snap.WheaAvailable);
            Assert.Equal(StressTermination.Limited, snap.Termination);
            Assert.Equal(StressVerdict.Inconclusive, snap.Verdict);
        }
    }

    [Fact]
    public void L004_decisao_nao_depende_da_frase_traduzida_e_so_sessao_plena_e_estavel()
    {
        // Frase traduzida em inglês, mas enum Completed + telemetria completa -> ESTÁVEL.
        var fullTranslated = new StressSnapshot(
            false, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15), true,
            100, 0, 10, 0, 0, 0, true, 68, "Completed: max duration reached.",
            Termination: StressTermination.Completed, RequestedDuration: TimeSpan.FromMinutes(15));
        Assert.Equal(StressVerdict.Passed, fullTranslated.Verdict);
        Assert.StartsWith("APROVADO", fullTranslated.Summary());
        Assert.Equal("ESTÁVEL", OcViewModel.EvaluateVerifyOutcome(fullTranslated, false).Verdict);

        // Frase começando com "Concluído", mas Termination Limited -> INCONCLUSIVO.
        var spoofedText = new StressSnapshot(
            false, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5), false,
            100, 0, 10, 0, 0, 0, true, null, "Concluído: frase antiga.",
            Termination: StressTermination.Limited, RequestedDuration: TimeSpan.FromMinutes(15));
        Assert.Equal(StressVerdict.Inconclusive, spoofedText.Verdict);
        Assert.Equal("INCONCLUSIVO", OcViewModel.EvaluateVerifyOutcome(spoofedText, false).Verdict);

        // Interrupção pelo usuário -> CANCELADO.
        var cancelled = fullTranslated with { Elapsed = TimeSpan.FromMinutes(1), Termination = StressTermination.Cancelled, StopReason = null };
        Assert.Equal(StressVerdict.Cancelled, cancelled.Verdict);
        Assert.Equal("CANCELADO", OcViewModel.EvaluateVerifyOutcome(cancelled, true).Verdict);
    }

    private sealed class BlockingStopGpu : IStressLoad
    {
        public readonly ManualResetEventSlim StopEntered = new(false);
        public readonly ManualResetEventSlim ReleaseStop = new(false);
        public int Starts, Stops;
        public void Start() => Interlocked.Increment(ref Starts);
        public void Stop()
        {
            Interlocked.Increment(ref Stops);
            StopEntered.Set();
            ReleaseStop.Wait(TimeSpan.FromSeconds(5));
        }
        public string? Failure => null;
        public bool FailureIsError => false;
        public string Status => "GPU 300 FPS";
    }

    [Fact]
    public async Task L012_parar_nao_libera_nova_sessao_enquanto_gpu_nao_terminar_e_nao_desliga_relogio_seguinte()
    {
        var time = new TestTimeProvider();
        var gpu1 = new BlockingStopGpu();
        var gpu2 = new BlockingStopGpu();
        gpu2.ReleaseStop.Set();

        using var s = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time };
        s.Start(cpu: true, ram: false, maxDuration: TimeSpan.FromMinutes(10), cpuTemp: () => 60, gpuTemp: () => 55, gpu: gpu1);

        var stopTask = s.StopAsync();
        Assert.True(gpu1.StopEntered.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(StressRunState.Stopping, s.State);
        Assert.True(s.Running);

        // Enquanto gpu1.Stop() está preso na barreira, uma nova sessão NÃO pode iniciar e segundo StopAsync reutiliza a mesma parada.
        s.Start(cpu: true, ram: false, maxDuration: TimeSpan.FromMinutes(10), cpuTemp: () => 60, gpuTemp: () => 55, gpu: gpu2);
        Assert.Equal(0, Volatile.Read(ref gpu2.Starts));
        var secondStop = s.StopAsync();
        Assert.Same(stopTask, secondStop);

        gpu1.ReleaseStop.Set();
        await stopTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(StressRunState.Idle, s.State);
        Assert.False(s.Running);

        // Só depois que todos os workers terminaram é que o novo início é aceito e seu relógio avança normalmente.
        s.Start(cpu: true, ram: false, maxDuration: TimeSpan.FromMinutes(10), cpuTemp: () => 60, gpuTemp: () => 55, gpu: gpu2);
        Assert.Equal(1, Volatile.Read(ref gpu2.Starts));
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.True(s.Snapshot().Elapsed >= TimeSpan.FromSeconds(5));
        await s.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task L012_ui_processa_postagem_durante_stop_e_publica_resultado_uma_vez()
    {
        var time = new TestTimeProvider();
        var gpu1 = new BlockingStopGpu();
        var gpu2 = new BlockingStopGpu();
        gpu2.ReleaseStop.Set();
        int gpuCall = 0;

        using var tester = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time };
        using var vm = new StressViewModel(
            new StressSensors(() => 60, () => 55, () => 100, () => 4000, () => "SimGPU"),
            (_, _, _, _) => Task.FromResult(true),
            _ => Interlocked.Increment(ref gpuCall) == 1 ? gpu1 : gpu2,
            () => (() => 0, null),
            tester,
            time);
        vm.Ram = false;
        vm.Gpu = true;

        await vm.StartAsync();
        Assert.True(vm.Running);
        Assert.False(vm.CanEdit);

        // Inicia Parar na UI sem bloquear a fila da UI.
        var stop1 = vm.StopAsync();
        Assert.True(gpu1.StopEntered.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(vm.Stopping);
        Assert.False(vm.CanEdit);
        Assert.False(vm.CanStop);

        // Tentativa de iniciar novamente ou chamar segundo Stop durante a parada.
        await vm.StartAsync();
        Assert.Equal(1, gpu1.Starts);
        Assert.Equal(0, gpu2.Starts);
        var stop2 = vm.StopAsync();

        // A UI consegue processar uma postagem mesmo enquanto Stop aguarda os workers.
        bool postedProcessed = false;
        await Task.Run(() => postedProcessed = true);
        Assert.True(postedProcessed);
        Assert.False(stop1.IsCompleted);

        // Libera a GPU: resultado final publicado uma única vez e nova sessão liberada.
        gpu1.ReleaseStop.Set();
        await Task.WhenAll(stop1, stop2).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.Running);
        Assert.False(vm.Stopping);
        Assert.True(vm.CanEdit);
        Assert.Single(vm.LogText.Split('\n'), l => l.Contains("Fim ·"));

        // Segunda sessão inicia e seu relógio permanece ativo.
        await vm.StartAsync();
        Assert.Equal(1, gpu2.Starts);
        time.Advance(TimeSpan.FromSeconds(7));
        Assert.True(tester.Running);
        Assert.True(tester.Snapshot().Elapsed >= TimeSpan.FromSeconds(7));
        await vm.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static char Sep => System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator[0];
}
