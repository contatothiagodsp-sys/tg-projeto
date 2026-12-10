using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Diagnostics;
using ThgOptimization.Core.Intelligence;
using ThgOptimization.ViewModels;

namespace ThgOptimization.Tests;

/// <summary>ViewModels da Fase 2 sem janela: Diagnóstico, Medir e comparar, Iniciar jogo.</summary>
public class DiagnosticsViewModelTests
{
    private static QuickValidationSnapshot Snap(double cpu) => new(DateTime.Now, "x", false, cpu, 50, 60, 70, 8000, 0.5, 0, 10, 0);

    private sealed class Fake
    {
        public string? Driver = "32.0.1";
        public double Cpu = 100;
        public IReadOnlyList<PcChange>? Changes;
        public string? Description;
        public string? Opened;
        public int Saves;

        public DiagnosticsServices Services() => new(
            changes => { Changes = changes; return CrashDoctor.Diagnose([new CrashEvent(DateTime.Now, CrashEventKind.UnexpectedShutdown, 0x124, "k", "41")], [], changes); },
            () => Snap(Cpu),
            () => Driver,
            () => [],
            () => @"C:\fake\relatorio.html",
            (d, _) => { Description = d; return Task.FromResult(@"C:\fake\suporte.zip"); },
            p => Opened = p);
    }

    [Fact]
    public async Task Analise_de_travamento_usa_as_mudancas_conhecidas()
    {
        var s = new AppSettings();
        s.GameSessions.Add(new GameSessionRecord(DateTime.Now.AddDays(-3), "CS2", 20, 300, 200, false, Driver: "31"));
        s.GameSessions.Add(new GameSessionRecord(DateTime.Now.AddDays(-1), "CS2", 20, 300, 200, false, Driver: "32"));
        var f = new Fake();
        var vm = new DiagnosticsViewModel(s, () => f.Saves++, f.Services());
        await vm.AnalyzeCrashesCommand.ExecuteAsync(null);
        Assert.Contains("WHEA_UNCORRECTABLE_ERROR", vm.CrashText);
        Assert.Contains(f.Changes!, c => c.What.Contains("31 → 32"));
        Assert.True(vm.Idle);
    }

    [Fact]
    public async Task Primeira_medicao_vira_referencia_e_troca_de_driver_compara()
    {
        var s = new AppSettings();
        var f = new Fake();
        var vm = new DiagnosticsViewModel(s, () => f.Saves++, f.Services());
        Assert.Contains("Ainda não há medição", vm.DriverStatusText);

        await vm.MeasureDriverCommand.ExecuteAsync(null);
        Assert.Equal("32.0.1", s.DriverBaseline);
        Assert.Equal(1, f.Saves);
        Assert.Contains("referência", vm.DriverResultText);
        Assert.Contains("o mesmo", vm.DriverStatusText);

        // Mesma versão: compara e não troca a referência.
        f.Cpu = 90;
        await vm.MeasureDriverCommand.ExecuteAsync(null);
        Assert.Equal(100, s.DriverBaselineSnapshot!.CpuResponseScore);
        Assert.Equal(1, f.Saves);

        f.Driver = "32.0.2";
        Assert.True(vm.DriverChanged);
        vm.RefreshDriverStatus();
        Assert.Contains("mudou de 32.0.1 para 32.0.2", vm.DriverStatusText);
        await vm.MeasureDriverCommand.ExecuteAsync(null);
        Assert.Equal("32.0.2", s.DriverBaseline);
        Assert.Equal(90, s.DriverBaselineSnapshot!.CpuResponseScore);
        Assert.False(vm.DriverChanged);
    }

    [Fact]
    public async Task Relatorio_e_pacote_guardam_o_arquivo_para_abrir()
    {
        var f = new Fake();
        var vm = new DiagnosticsViewModel(new AppSettings(), () => { }, f.Services());
        Assert.False(vm.HasLastFile);
        await vm.SaveReportCommand.ExecuteAsync(null);
        Assert.Contains("relatorio.html", vm.ReportText);
        vm.BundleDescription = "  tela azul jogando  ";
        await vm.BuildBundleCommand.ExecuteAsync(null);
        Assert.Equal("tela azul jogando", f.Description);
        Assert.True(vm.HasLastFile);
        vm.OpenLastCommand.Execute(null);
        Assert.Equal(@"C:\fake\suporte.zip", f.Opened);
    }
}

public class GameLabViewModelTests
{
    private sealed class Fake
    {
        public ActiveGame? Game = new(1234, "CS2");
        public double FrameMs = 10;
        public int Seconds = 40;
        public int Captures;
        public PresentMonSummary? Last;

        public GameLabServices Services() => new(
            () => Game,
            () => new LoadSample(50, 95, 99, "Core #0", 40, 40, 60, 60, false, 200),
            (pid, d, onFrames, frames, ct) =>
            {
                Captures++;
                int n = (int)(Seconds * 1000 / FrameMs);
                frames.AddRange(Enumerable.Range(0, n).Select(i => FrameMs * (1 + 0.02 * Math.Sin(i + Captures))));
                return Task.FromResult<PresentMonSummary?>(new PresentMonSummary(Game!.Name, n, Seconds, 1000 / FrameMs, 800 / FrameMs, null, 0.9, 3, 25, 1, null, "DXGI", "Flip", PresentMonLimit.Gpu));
            },
            s => Last = s,
            _ => { });
    }

    private static string Temp() => Path.Combine(Path.GetTempPath(), "thg-lab-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Sem_jogo_aberto_nao_mede()
    {
        var f = new Fake { Game = null };
        var vm = new GameLabViewModel(new AppSettings(), () => { }, f.Services());
        await vm.MeasureCommand.ExecuteAsync(null);
        Assert.Contains("Abra um jogo", vm.StatusText);
        Assert.Equal(0, f.Captures);
    }

    [Fact]
    public async Task Medicao_mostra_resultado_e_latencia()
    {
        var f = new Fake();
        var vm = new GameLabViewModel(new AppSettings(), () => { }, f.Services());
        await vm.MeasureCommand.ExecuteAsync(null);
        Assert.Contains("CS2", vm.ResultText);
        Assert.Contains("Da CPU à tela", vm.LatencyText);
        Assert.NotNull(f.Last);
    }

    [Fact]
    public async Task Lab_a_b_compara_guarda_e_gera_relatorio()
    {
        var s = new AppSettings();
        var f = new Fake();
        string folder = Temp();
        var vm = new GameLabViewModel(s, () => { }, f.Services()) { Folder = folder };
        try
        {
            await vm.CaptureACommand.ExecuteAsync(null);
            Assert.Equal(1, vm.CountA);
            f.FrameMs = 8; // B mais rápido
            await vm.CaptureBCommand.ExecuteAsync(null);
            Assert.Equal(1, vm.CountB);
            Assert.Contains("FPS médio +", vm.LabText);
            Assert.Equal(2, s.BenchLabSessions.Count);
            Assert.Single(s.AbComparisons);

            vm.SaveLabReportCommand.Execute(null);
            Assert.True(vm.HasLastFile);
            Assert.True(File.Exists(vm.LastFile));

            // Outro jogo no meio do teste não entra.
            f.Game = new ActiveGame(99, "Forza");
            await vm.CaptureACommand.ExecuteAsync(null);
            Assert.Equal(1, vm.CountA);
            Assert.Contains("NOVO TESTE", vm.LabText);

            vm.NewTestCommand.Execute(null);
            Assert.Equal(0, vm.CountA);
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task Captura_curta_e_descartada()
    {
        var f = new Fake { Seconds = 10 };
        var vm = new GameLabViewModel(new AppSettings(), () => { }, f.Services());
        await vm.CaptureACommand.ExecuteAsync(null);
        Assert.Equal(0, vm.CountA);
        Assert.Contains("descartada", vm.LabText);
    }

    [Fact]
    public void Gargalo_ao_vivo_mede_e_exporta()
    {
        string folder = Temp();
        var vm = new GameLabViewModel(new AppSettings(), () => { }, new Fake().Services()) { Folder = folder };
        try
        {
            vm.ExportLiveCommand.Execute(null);
            Assert.Contains("Nada para exportar", vm.LiveDistribution);
            vm.ToggleLiveCommand.Execute(null);
            Assert.True(vm.LiveOn);
            Assert.Equal("Parar o gargalo ao vivo", vm.LiveButtonText);
            vm.AddLive(new LoadSample(50, 95, 99, "Core #0", 40, 40, 60, 60, false, 200));
            Assert.StartsWith("Gargalo de CPU", vm.LiveTitle);
            Assert.Contains("1 s medidos", vm.LiveDistribution);
            vm.ExportLiveCommand.Execute(null);
            Assert.EndsWith("-gargalo.csv", vm.LastFile);
            Assert.Contains("Cpu", File.ReadAllText(vm.LastFile!));
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }
}

public class GameLaunchViewModelTests
{
    [Fact]
    public async Task Perfil_e_salvo_por_jogo_e_vai_para_o_lancador()
    {
        var s = new AppSettings();
        s.GameProfiles["Apex"] = new GameProfile { WinMode = "borderless", Res = "1920x1080", Style = "source", Extra = "-novid" };
        int saves = 0;
        GameProfile? used = null;
        var vm = new GameLaunchViewModel(s, () => saves++, (g, p, status, learned, ct) =>
        {
            used = p;
            status("Iniciando…");
            learned(@"D:\Jogos\Apex\r5apex.exe");
            return Task.CompletedTask;
        });
        Assert.False(vm.HasGame);

        vm.Select(new LibGame { Store = "EA", Id = "1", Name = "Apex", ExePath = @"D:\Jogos\Apex\r5apex.exe" });
        Assert.Equal(2, vm.WinModeIndex);
        Assert.Equal(0, saves); // carregar não grava
        Assert.Contains("Argumentos: -windowed -noborder -w 1920 -h 1080 -novid", vm.ArgsText);

        vm.RefreshIndex = Array.IndexOf(GameLaunchViewModel.RefreshRates, 240);
        vm.GpuHigh = true;
        Assert.Equal(240, s.GameProfiles["Apex"].Hz);
        Assert.True(s.GameProfiles["Apex"].GpuHigh);
        Assert.Contains("-refresh 240", vm.ArgsText);

        await vm.PlayCommand.ExecuteAsync(null);
        Assert.Equal(240, used!.Hz);
        Assert.Contains("fechou", vm.StatusText);
        Assert.False(vm.Running);
    }

    [Fact]
    public async Task Falha_ao_abrir_aparece()
    {
        var vm = new GameLaunchViewModel(new AppSettings(), () => { }, (_, _, _, _, _) => throw new InvalidOperationException("Steam fechada"));
        vm.Select(new LibGame { Store = "Steam", Id = "730", Name = "CS2" });
        Assert.StartsWith("Sem argumentos", vm.ArgsText);
        await vm.PlayCommand.ExecuteAsync(null);
        Assert.Contains("Steam fechada", vm.StatusText);
    }
}
