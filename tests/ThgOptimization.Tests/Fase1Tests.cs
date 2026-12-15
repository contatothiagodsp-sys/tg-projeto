using System.Diagnostics;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

public class GpuWorkerProtocolTests
{
    [Fact]
    public void Pedido_vai_e_volta_pelos_argumentos()
    {
        var req = new GpuWorkerRequest(GpuWorkerRequest.Game, 1920, 1080, false, 1, 64, 0, 30, "NVIDIA GeForce RTX 5070");
        Assert.Equal(req, GpuWorkerRequest.Parse(req.ToArgs()));
    }

    [Fact]
    public void Pedido_invalido_ou_absurdo_nao_passa()
    {
        Assert.Null(GpuWorkerRequest.Parse(new[] { "--bench-worker", "rm" }));
        Assert.Null(GpuWorkerRequest.Parse(new[] { "--outra-coisa" }));
        var r = GpuWorkerRequest.Parse(new[] { "--bench-worker", "burn", "--w", "99999", "--secs", "-5", "--shells", "abc" })!;
        Assert.Equal(7680, r.Width);
        Assert.Equal(5, r.Seconds);
        Assert.Equal(128, r.Shells);
    }

    [Fact]
    public void Mensagem_vai_e_volta()
    {
        var m = new GpuWorkerMessage("result", AvgFps: 123.5, Low1Fps: 90, Frames: 7000, Adapter: "AMD Radeon RX 9070", Width: 1920, Height: 1080);
        Assert.Equal(m, GpuWorkerMessage.TryParse(m.Format()));
        Assert.Equal(1235, m.GameScore);
        Assert.Null(GpuWorkerMessage.TryParse("qualquer coisa"));
        Assert.Null(GpuWorkerMessage.TryParse("THG {quebrado"));
    }

    [Fact]
    public void Linhas_atualizam_o_cliente()
    {
        var c = new GpuWorkerClient(new GpuWorkerRequest(GpuWorkerRequest.Burn));
        c.Feed(new GpuWorkerMessage("status", Fps: 812, Frames: 4000, Adapter: "RX 9070").Format());
        Assert.Equal(812, c.Fps);
        Assert.Equal("RX 9070", c.Adapter);
        Assert.Equal("GPU 812 FPS", c.Status);
        Assert.Null(c.Failure);
        c.Feed(new GpuWorkerMessage("closed").Format());
        Assert.True(c.ClosedByUser);
        Assert.False(c.FailureIsError);
        Assert.StartsWith("Interrompido", c.Failure);
    }

    [Fact]
    public void Processo_que_some_sem_resultado_reprova()
    {
        var c = new GpuWorkerClient(new GpuWorkerRequest(GpuWorkerRequest.Burn));
        c.Feed(new GpuWorkerMessage("status", Fps: 500).Format());
        c.Exited(-1073741819);
        Assert.True(c.FailureIsError);
        Assert.Contains("TDR", c.Failure);
    }

    [Fact]
    public void Parada_pedida_nao_vira_erro()
    {
        var c = new GpuWorkerClient(new GpuWorkerRequest(GpuWorkerRequest.Burn));
        c.Stop();
        c.Exited(1);
        Assert.Null(c.Failure);
    }

    private static string Cmd => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [Fact]
    public async Task Processo_de_verdade_entrega_o_resultado()
    {
        // As aspas do JSON passariam escapadas pela linha de comando: o eco sai de um .cmd.
        string script = Path.Combine(Path.GetTempPath(), $"thg-worker-{Guid.NewGuid():N}.cmd");
        File.WriteAllText(script, "@echo off\r\necho THG {\"kind\":\"result\",\"avgFps\":100,\"frames\":6000}\r\n");
        using var c = new GpuWorkerClient(new GpuWorkerRequest(GpuWorkerRequest.Game), Cmd, new[] { "/c", script });
        c.Start();
        var r = await c.Completion.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.NotNull(r);
        Assert.Equal(100, r!.AvgFps);
        Assert.Null(c.Failure);
    }

    [Fact]
    public async Task Resultado_sem_EOF_conclui_ao_receber_result()
    {
        string script = Path.Combine(Path.GetTempPath(), $"thg-worker-{Guid.NewGuid():N}.cmd");
        File.WriteAllText(script, "@echo off\r\necho THG {\"kind\":\"result\",\"avgFps\":100,\"frames\":6000}\r\nset /p x=\r\n");
        using var c = new GpuWorkerClient(new GpuWorkerRequest(GpuWorkerRequest.Game), Cmd, new[] { "/c", script });
        c.Start();
        var r = await c.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(r);
        Assert.Equal(100, r!.AvgFps);
        c.Stop();
    }

    [Fact]
    public async Task Processo_que_cai_reprova()
    {
        using var c = new GpuWorkerClient(new GpuWorkerRequest(GpuWorkerRequest.Burn), Cmd, new[] { "/c", "exit 3" });
        c.Start();
        Assert.Null(await c.Completion.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.True(c.FailureIsError);
        Assert.Contains("código 3", c.Error);
    }

    [Fact]
    public void Exe_que_nao_existe_reprova_sem_excecao()
    {
        var c = new GpuWorkerClient(new GpuWorkerRequest(GpuWorkerRequest.Burn), @"C:\nao\existe\tHg.exe");
        c.Start();
        Assert.True(c.FailureIsError);
        Assert.True(c.Completion.IsCompleted);
    }

    [Fact]
    public void Worker_com_argumentos_invalidos_sai_com_codigo_2()
    {
        Assert.Equal(2, BenchWorker.Main(new[] { "--bench-worker", "nada" }));
    }

    internal sealed class LiveGpuFactAttribute : FactAttribute
    {
        public LiveGpuFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("THG_GPU_LIVE") != "1")
                Skip = "manual: exige GPU real e THG_GPU_LIVE=1 (o CI não tem placa de vídeo).";
        }
    }

    /// <summary>Abre a janela de verdade e usa a GPU: só com THG_GPU_LIVE=1 (o CI não tem placa de vídeo).</summary>
    [LiveGpuFact]
    public async Task Cena_de_jogo_real_roda_em_outro_processo()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "tHgOptimization.exe");
        Assert.True(File.Exists(exe), exe);
        using var c = new GpuWorkerClient(new GpuWorkerRequest(GpuWorkerRequest.Game, 640, 360, Seconds: 5), exe);
        c.Start();
        var r = await c.Completion.WaitAsync(TimeSpan.FromSeconds(90));
        Assert.True(r != null, c.Error ?? c.Failure);
        Assert.True(r!.AvgFps > 0);
        Assert.False(string.IsNullOrEmpty(r.Adapter));
    }

    [LiveGpuFact]
    public async Task Stress_de_gpu_real_para_com_stop()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "tHgOptimization.exe");
        using var c = new GpuWorkerClient(new GpuWorkerRequest(GpuWorkerRequest.Burn, 640, 360, Msaa: 1, Shells: 32, Iterations: 8), exe);
        c.Start();
        var sw = Stopwatch.StartNew();
        while (c.Fps <= 0 && sw.Elapsed < TimeSpan.FromSeconds(30) && c.Failure == null) await Task.Delay(200);
        Assert.True(c.Fps > 0, c.Failure ?? "sem FPS");
        c.Stop();
        var r = await c.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(c.Failure);
        Assert.True(r?.Frames > 0);
    }
}

public class StressGpuTests
{
    private sealed class FakeLoad : IStressLoad
    {
        public bool Started, Stopped;
        public void Start() => Started = true;
        public void Stop() => Stopped = true;
        public string? Failure { get; set; }
        public bool FailureIsError { get; set; }
        public string Status => "GPU 500 FPS";
    }

    private static StressTester Small() => new() { CpuThreadsOverride = 1, RamBytesOverride = 8L << 20, SensorLossGrace = TimeSpan.FromSeconds(1) };

    private static bool WaitUntil(Func<bool> c)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(15)) { if (c()) return true; Thread.Sleep(50); }
        return c();
    }

    [Fact]
    public void Queda_da_gpu_reprova_e_para_tudo()
    {
        using var s = Small();
        var gpu = new FakeLoad();
        s.Start(cpu: true, ram: false, cpuTemp: () => 60, gpuTemp: () => 60, gpu: gpu);
        Assert.True(gpu.Started);
        gpu.FailureIsError = true;
        gpu.Failure = "REPROVADO: o teste de GPU caiu sem aviso.";
        Assert.True(WaitUntil(() => !s.Running));
        var snap = s.Snapshot();
        Assert.True(snap.Failed);
        Assert.Equal(1, snap.GpuErrors);
        Assert.True(gpu.Stopped);
        Assert.StartsWith("REPROVADO", snap.Summary());
        Assert.Contains("GPU: caiu", snap.Summary());
    }

    [Fact]
    public void Janela_fechada_interrompe_sem_reprovar()
    {
        using var s = Small();
        var gpu = new FakeLoad();
        s.Start(cpu: false, ram: false, cpuTemp: () => null, gpuTemp: () => 60, gpu: gpu);
        Assert.True(s.ThermalProtection); // só GPU: a temperatura da CPU não é exigida
        gpu.Failure = "Interrompido: a janela do teste de GPU foi fechada.";
        Assert.True(WaitUntil(() => !s.Running));
        Assert.False(s.Snapshot().Failed);
        Assert.StartsWith("Interrompido", s.Snapshot().Summary());
    }

    [Fact]
    public void Gpu_quente_corta()
    {
        using var s = Small();
        double temp = 70;
        s.Start(cpu: true, ram: false, cpuTemp: () => 60, gpuTemp: () => temp, gpu: new FakeLoad());
        temp = 89;
        Assert.True(WaitUntil(() => !s.Running));
        Assert.Contains("GPU atingiu 89", s.Snapshot().StopReason);
        Assert.Equal(89, s.Snapshot().MaxGpuTempC);
    }

    [Fact]
    public void Gpu_sem_temperatura_limita_a_5_min()
    {
        using var s = Small();
        s.Start(cpu: true, ram: false, maxDuration: TimeSpan.FromHours(2), cpuTemp: () => 60, gpuTemp: () => null, gpu: new FakeLoad());
        Assert.False(s.ThermalProtection);
        Assert.Equal(StressTester.NoSensorMaxDuration, s.MaxDuration);
        s.Stop();
    }

    [Fact]
    public void Linha_ao_vivo_mostra_a_gpu()
    {
        using var s = Small();
        s.Start(cpu: true, ram: false, cpuTemp: () => 60, gpuTemp: () => 71, gpu: new FakeLoad());
        Assert.True(WaitUntil(() => s.Snapshot().MaxGpuTempC != null));
        Assert.Contains("GPU 500 FPS (máx. 71", s.Snapshot().LiveLine(60, null));
        s.Stop();
    }
}

public class PerCoreTestTests
{
    private static readonly IReadOnlyList<(int, ushort, byte)> TwoCores = new[] { (0, (ushort)0, (byte)0), (1, (ushort)0, (byte)1) };

    [Fact]
    public void Nucleos_sem_erro_aprovam()
    {
        if (Environment.ProcessorCount < 2) return;
        var r = new PerCoreTest().Run(TimeSpan.FromMilliseconds(200), CancellationToken.None, TwoCores);
        Assert.True(r.Passed, r.Summary());
        Assert.All(r.Cores, c => Assert.True(c.Batches > 0));
        Assert.StartsWith("APROVADO", r.Summary());
    }

    [Fact]
    public void Erro_aponta_o_nucleo()
    {
        if (Environment.ProcessorCount < 2) return;
        var r = new PerCoreTest { InjectErrorAt = 1 }.Run(TimeSpan.FromMilliseconds(200), CancellationToken.None, TwoCores);
        Assert.False(r.Passed);
        Assert.Equal(new[] { 1 }, r.FailedCores.Select(c => c.Core));
        Assert.StartsWith("REPROVADO · 1 núcleo(s) com erro: 1", r.Summary());
        Assert.Contains("Curve Optimizer", r.Summary());
    }

    [Fact]
    public void Um_teste_por_nucleo_fisico()
    {
        var cpus = new List<LogicalCpu>
        {
            new(0, 0, 0, CoreId: 0, CacheId: 0, EfficiencyClass: 0), new(1, 0, 1, CoreId: 0, CacheId: 0, EfficiencyClass: 0),
            new(2, 0, 2, CoreId: 1, CacheId: 0, EfficiencyClass: 0), new(3, 0, 3, CoreId: 1, CacheId: 0, EfficiencyClass: 0),
        };
        var cores = PerCoreTest.PhysicalCores(cpus);
        Assert.Equal(new byte[] { 0, 2 }, cores.Select(c => c.Index));
    }

    [Fact]
    public void Cancelar_interrompe()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var r = new PerCoreTest().Run(TimeSpan.FromSeconds(10), cts.Token, TwoCores);
        Assert.True(r.Cancelled);
        Assert.False(r.Passed);
    }
}

public class ThrottleAnalyzerTests
{
    private static List<StressSample> Series(int seconds, Func<int, double> clock, Func<int, double> temp, Func<int, double> power) =>
        Enumerable.Range(0, seconds).Select(s => new StressSample(s, temp(s), power(s), clock(s), null)).ToList();

    [Fact]
    public void Clock_estavel_sem_throttling()
    {
        var r = ThrottleAnalyzer.Analyze(Series(300, _ => 5000, _ => 80, _ => 140));
        Assert.Equal(ThrottleKind.None, r.Kind);
        Assert.StartsWith("Sem throttling", r.Text);
    }

    [Fact]
    public void Clock_cai_com_calor_e_termico()
    {
        var r = ThrottleAnalyzer.Analyze(Series(300, s => s < 150 ? 5000 : 4500, s => s < 150 ? 85 : 94, _ => 140));
        Assert.Equal(ThrottleKind.Thermal, r.Kind);
        Assert.Equal(10, r.ClockDropPercent!.Value, 1);
        Assert.True(r.SecondsHot > 100);
    }

    [Fact]
    public void Clock_e_potencia_caem_frio_e_limite_de_potencia()
    {
        var r = ThrottleAnalyzer.Analyze(Series(300, s => s < 150 ? 5000 : 4600, _ => 75, s => s < 150 ? 140 : 105));
        Assert.Equal(ThrottleKind.Power, r.Kind);
    }

    [Fact]
    public void Pouco_tempo_ou_sem_clock_nao_conclui()
    {
        Assert.Equal(ThrottleKind.NotEnoughData, ThrottleAnalyzer.Analyze(Series(60, _ => 5000, _ => 80, _ => 140)).Kind);
        var noClock = Enumerable.Range(0, 300).Select(s => new StressSample(s, 80, 140, null, null)).ToList();
        Assert.Equal(ThrottleKind.NotEnoughData, ThrottleAnalyzer.Analyze(noClock).Kind);
    }
}

public class BenchHistoryTests
{
    [Fact]
    public void Guarda_ate_20_por_teste_sem_mexer_nos_outros()
    {
        var list = new List<BenchRecord> { new(DateTime.Now.AddDays(-9), BenchTests.Disk, 1, "") };
        for (int i = 0; i < 25; i++) BenchHistory.Add(list, new BenchRecord(DateTime.Now.AddMinutes(i), BenchTests.CpuMulti, 1000 + i, ""));
        Assert.Equal(20, BenchHistory.For(list, BenchTests.CpuMulti).Count);
        Assert.Single(BenchHistory.For(list, BenchTests.Disk));
        Assert.Equal(1024, BenchHistory.For(list, BenchTests.CpuMulti)[0].Score);
    }

    [Fact]
    public void Compara_com_o_anterior_e_o_melhor()
    {
        var list = new List<BenchRecord>
        {
            new(DateTime.Now.AddDays(-2), BenchTests.CpuMulti, 5000, ""),
            new(DateTime.Now.AddDays(-1), BenchTests.CpuMulti, 4000, ""),
        };
        Assert.Null(BenchHistory.Compare(list, BenchTests.GpuGame, 100));
        string text = BenchHistory.Compare(list, BenchTests.CpuMulti, 4400)!;
        Assert.Contains("vs. anterior (4", text);
        Assert.Contains("+10", text);
        Assert.Contains("vs. melhor (5", text);
    }

    [Fact]
    public void Cartao_e_um_png_do_tamanho_certo()
    {
        byte[] png = ShareCard.Render(BenchTests.CpuMulti, 4512, "pontos", new[] { "AMD Ryzen 7 7700X", "16 threads" }, "Referência: 4.500", DateTime.Now);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
        using var bmp = SkiaSharp.SKBitmap.Decode(png);
        Assert.Equal(ShareCard.Width, bmp.Width);
        Assert.Equal(ShareCard.Height, bmp.Height);
    }
}

public class RestoredEnginesTests
{
    [Fact]
    public void Render_de_cpu_conta_amostras()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        var r = new BenchRenderer().Run(2, TimeSpan.Zero, cts.Token);
        Assert.True(r.Samples > 0);
        Assert.True(r.Score > 0);
    }

    [Fact]
    public void Simulacao_de_jogo_mede_fps()
    {
        var r = new GameSimBench().Run(TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.True(r.Frames > 0);
        Assert.True(r.AvgFps > 0);
        Assert.True(r.Low1Fps > 0);
    }
}
