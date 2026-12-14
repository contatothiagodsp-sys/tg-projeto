using System.Diagnostics;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.ViewModels;

namespace ThgOptimization.Tests;

/// <summary>ViewModels das telas de Stress e Benchmarks, sem janela: tudo que a tela mostra sai daqui.</summary>
public class StressViewModelTests
{
    private sealed class FakeLoad : IStressLoad
    {
        public GpuWorkerRequest? Request;
        public void Start() { }
        public void Stop() { }
        public string? Failure { get; set; }
        public bool FailureIsError { get; set; }
        public string Status => "GPU 400 FPS";
    }

    private static StressSensors Sensors(double? cpu = 60, double? gpu = 55) =>
        new(() => cpu, () => gpu, () => 120, () => 5000, () => "AMD Radeon RX 9070");

    private static Task<bool> Yes(string a, string b, string c, string? d) => Task.FromResult(true);
    private static Task<bool> No(string a, string b, string c, string? d) => Task.FromResult(false);

    private static StressTester Small() => new() { CpuThreadsOverride = 1, RamBytesOverride = 8L << 20, SensorLossGrace = TimeSpan.FromSeconds(1) };

    private static StressViewModel Vm(StressSensors? s = null, Func<string, string, string, string?, Task<bool>>? confirm = null, FakeLoad? gpu = null,
                                      int whea = 0) =>
        new(s ?? Sensors(), confirm ?? Yes, r => { if (gpu != null) gpu.Request = r; return gpu ?? new FakeLoad(); },
            () => (() => whea, null), Small());

    private static bool WaitUntil(StressViewModel vm, Func<bool> c)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(15)) { vm.Tick(); if (c()) return true; Thread.Sleep(50); }
        return c();
    }

    [Fact]
    public async Task Sem_componente_nao_comeca()
    {
        using var vm = Vm();
        vm.Cpu = vm.Ram = vm.Gpu = false;
        await vm.StartAsync();
        Assert.False(vm.Running);
        Assert.Contains("Marque pelo menos um", vm.StatusText);
    }

    [Fact]
    public async Task Sem_sensor_e_sem_confirmacao_nao_comeca()
    {
        using var vm = Vm(Sensors(cpu: null), No);
        await vm.StartAsync();
        Assert.False(vm.Running);
    }

    [Fact]
    public async Task Cpu_e_gpu_ao_vivo_e_queda_da_gpu_reprova()
    {
        var gpu = new FakeLoad();
        using var vm = Vm(gpu: gpu);
        vm.Ram = false;
        vm.Gpu = true;
        vm.GpuResolutionIndex = 2;
        vm.GpuIntensityIndex = 2;
        await vm.StartAsync();
        Assert.True(vm.Running);
        Assert.False(vm.CanEdit);
        Assert.True(gpu.Request!.Fullscreen);
        Assert.Equal(8, gpu.Request.Msaa);
        Assert.Equal("AMD Radeon RX 9070", gpu.Request.Adapter);
        Assert.True(WaitUntil(vm, () => vm.StatusText.Contains("GPU 400 FPS") && vm.CpuTempSeries.Count > 0));
        Assert.Contains("Iniciado · CPU sim · RAM não · GPU Tela cheia, pesada", vm.LogText);

        gpu.FailureIsError = true;
        gpu.Failure = "REPROVADO: o teste de GPU caiu sem aviso.";
        Assert.True(WaitUntil(vm, () => !vm.Running));
        Assert.Equal("REPROVADO", vm.StatusText);
        Assert.StartsWith("REPROVADO", vm.SummaryText);
        Assert.Contains("caiu sem aviso", vm.LogText);
        Assert.StartsWith("Throttling: precisa", vm.ThrottleText);
    }

    [Fact]
    public async Task Parar_mostra_o_resumo_uma_vez()
    {
        using var vm = Vm();
        vm.Gpu = false;
        await vm.StartAsync();
        await vm.StopAsync();
        Assert.False(vm.Running);
        Assert.Equal("Parado", vm.StatusText);
        Assert.StartsWith("Interrompido", vm.SummaryText);
        Assert.Contains("Parado pelo usuário", vm.LogText);
        vm.Tick();
        Assert.Single(vm.LogText.Split('\n'), l => l.Contains("Fim ·"));
    }

    [Fact]
    public async Task Whea_reprova()
    {
        using var vm = Vm(whea: 1);
        vm.Ram = false;
        await vm.StartAsync();
        Assert.True(WaitUntil(vm, () => !vm.Running));
        Assert.Contains("WHEA", vm.SummaryText);
        Assert.Equal("REPROVADO", vm.StatusText);
    }

    [Fact]
    public async Task Validar_expo_xmp_usa_so_ram_e_da_o_veredito_do_guia()
    {
        using var vm = Vm();
        await vm.ValidateRamAsync();
        Assert.False(vm.Cpu);
        Assert.True(vm.Ram);
        Assert.Equal(3, vm.RamFractionIndex);
        Assert.Contains("Validação EXPO/XMP iniciada", vm.LogText);
        await vm.StopAsync();
        Assert.Contains("EXPO/XMP:", vm.SummaryText);
    }

    [Fact]
    public async Task Teste_por_nucleo_pela_tela()
    {
        using var vm = new StressViewModel(Sensors(), Yes, tester: Small()) { PerCoreDurationOverride = TimeSpan.FromMilliseconds(30) };
        await vm.RunPerCoreAsync();
        Assert.False(vm.PerCoreRunning);
        Assert.StartsWith("APROVADO", vm.PerCoreText);
    }
}

public class BenchViewModelTests
{
    private static string Cmd => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    private static GpuWorkerClient FakeGpu(string json)
    {
        string script = Path.Combine(Path.GetTempPath(), $"thg-vm-{Guid.NewGuid():N}.cmd");
        File.WriteAllText(script, "@echo off\r\necho THG " + json + "\r\n");
        return new GpuWorkerClient(new GpuWorkerRequest(GpuWorkerRequest.Game), Cmd, new[] { "/c", script });
    }

    [Fact]
    public async Task Simulacao_grava_historico_e_compara_na_segunda_vez()
    {
        var settings = new AppSettings();
        int saves = 0;
        var vm = new BenchViewModel(settings, () => saves++, () => "AMD Ryzen 7 7700X 8-Core Processor", () => "") { SimDuration = TimeSpan.FromMilliseconds(300) };
        await vm.RunSimAsync();
        Assert.Contains("FPS", vm.SimText);
        Assert.Single(settings.BenchRecords);
        Assert.Equal(1, saves);
        Assert.False(vm.Busy);
        await vm.RunSimAsync();
        Assert.Contains("vs. anterior", vm.SimText);
        Assert.Contains("CPU de jogo", vm.HistoryText);
    }

    [Fact]
    public async Task Gpu_por_processo_vira_nota_com_referencia()
    {
        var settings = new AppSettings();
        var vm = new BenchViewModel(settings, () => { }, () => "", () => "NVIDIA GeForce RTX 5070",
            _ => FakeGpu("{\"kind\":\"result\",\"avgFps\":680,\"low1Fps\":500,\"frames\":40000,\"width\":1920,\"height\":1080,\"adapter\":\"NVIDIA GeForce RTX 5070\"}"));
        await vm.RunGpuAsync();
        Assert.Contains("6.800 pts", vm.GpuText.Replace(' ', ' ').Replace(",", "."));
        Assert.Contains("Referência para RTX 5070", vm.GpuText);
        Assert.Equal(6800, settings.BenchRecords[0].Score);
    }

    [Fact]
    public async Task Gpu_que_cai_mostra_o_motivo_e_nao_grava()
    {
        var settings = new AppSettings();
        string script = Path.Combine(Path.GetTempPath(), $"thg-vm-{Guid.NewGuid():N}.cmd");
        File.WriteAllText(script, "@exit 5\r\n");
        var vm = new BenchViewModel(settings, () => { }, () => "", () => "",
            _ => new GpuWorkerClient(new GpuWorkerRequest(GpuWorkerRequest.Game), Cmd, new[] { "/c", script }));
        await vm.RunGpuAsync();
        Assert.Contains("TDR", vm.GpuText);
        Assert.Empty(settings.BenchRecords);
    }

    [Fact]
    public async Task Cancelar_render_nao_grava()
    {
        var settings = new AppSettings();
        var vm = new BenchViewModel(settings, () => { }, () => "", () => "");
        var run = vm.RunCpuMultiAsync();
        Assert.True(vm.Busy);
        vm.Cancel();
        await run;
        Assert.Equal("Cancelado", vm.CpuMultiText);
        Assert.Empty(settings.BenchRecords);
    }

    [Fact]
    public async Task Cartao_sai_do_ultimo_resultado()
    {
        string folder = Path.Combine(Path.GetTempPath(), "thg-cards-" + Guid.NewGuid().ToString("N"));
        var vm = new BenchViewModel(new AppSettings(), () => { }, () => "CPU", () => "") { SimDuration = TimeSpan.FromMilliseconds(200), CardFolder = folder };
        Assert.Null(vm.Share(BenchTests.GameSim));
        Assert.Contains("Rode o teste", vm.ShareText);
        await vm.RunSimAsync();
        string? path = vm.Share(BenchTests.GameSim);
        Assert.True(File.Exists(path));
        Directory.Delete(folder, true);
    }

    [Fact]
    public void Ram_e_disco_entram_no_historico()
    {
        var settings = new AppSettings();
        var vm = new BenchViewModel(settings, () => { }, () => "", () => "");
        vm.RecordExternal(BenchTests.Disk, 7000, "C: Seq Leitura 7000 MB/s");
        Assert.Contains("Disco · melhor 7", vm.HistoryText);
    }
}
