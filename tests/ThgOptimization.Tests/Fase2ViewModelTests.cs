using System.Globalization;
using System.Text;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Diagnostics;
using ThgOptimization.Core.Intelligence;
using ThgOptimization.Infrastructure;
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
        public double? EdgeLossSeconds;
        public double PauseMs;
        public bool SwitchGameAfterCapture;
        public TimeSpan? LastRequested;
        public int Captures;
        public PresentMonSummary? Last;

        public GameLabServices Services() => new(
            () => Game,
            () => new LoadSample(50, 95, 99, "Core #0", 40, 40, 60, 60, false, 200),
            (pid, d, onFrames, frames, ct) =>
            {
                Captures++;
                LastRequested = d;
                double total = EdgeLossSeconds is double loss ? d.TotalSeconds - loss : Seconds;
                int n = (int)(total * 1000 / FrameMs);
                frames.AddRange(Enumerable.Range(0, n).Select(i => FrameMs * (1 + 0.02 * Math.Sin(i + Captures))));
                if (PauseMs > 0) frames[n / 2] += PauseMs;
                if (SwitchGameAfterCapture) Game = new ActiveGame(99, "Forza");
                return Task.FromResult<PresentMonSummary?>(new PresentMonSummary(Game!.Name, n, total, 1000 / FrameMs, 800 / FrameMs, null, 0.9, 3, 25, 1, null, "DXGI", "Flip", PresentMonLimit.Gpu));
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
    public async Task Captura_com_perda_de_borda_pede_margem_e_aceita_30_s_uteis()
    {
        var s = new AppSettings();
        var f = new Fake { EdgeLossSeconds = 0.02 };
        var vm = new GameLabViewModel(s, () => { }, f.Services());
        await vm.CaptureACommand.ExecuteAsync(null);
        Assert.Equal(1, vm.CountA);
        Assert.True(f.LastRequested!.Value.TotalSeconds > 30);
        Assert.InRange(s.BenchLabSessions[0].DurationSeconds, 30, 30.1);
        Assert.Equal(32, vm.LastCaptureCheck!.RequestedSeconds, 1);
        Assert.InRange(vm.LastCaptureCheck.UsefulSeconds, 30, 30.05);
        Assert.Equal("aceita", vm.LastCaptureCheck.Reason);
        Assert.Equal(0, vm.LabDiscards);
    }

    [Fact]
    public async Task Troca_de_jogo_durante_a_captura_descarta()
    {
        var f = new Fake { SwitchGameAfterCapture = true };
        var vm = new GameLabViewModel(new AppSettings(), () => { }, f.Services());
        await vm.CaptureACommand.ExecuteAsync(null);
        Assert.Equal(0, vm.CountA);
        Assert.Contains("mudou", vm.LabText);
    }

    [Fact]
    public async Task Captura_com_pausa_e_descartada()
    {
        var f = new Fake { Seconds = 31, PauseMs = 1500 };
        var vm = new GameLabViewModel(new AppSettings(), () => { }, f.Services());
        await vm.CaptureACommand.ExecuteAsync(null);
        Assert.Equal(0, vm.CountA);
        Assert.Contains("Pausa", vm.LabText);
        Assert.Equal(1, vm.LabDiscards);
        Assert.Contains("Pausa", vm.LastCaptureCheck!.Reason);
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

public class BenchLabCaptureTests
{
    private const string Header = "Application,ProcessID,PresentRuntime,PresentMode,MsBetweenPresents,MsGPUBusy";

    private static string Csv(double seconds, double frameMs = 10, double? pauseMs = null, string app = "CS2", string? switchTo = null)
    {
        int n = (int)Math.Round(seconds * 1000 / frameMs);
        var sb = new StringBuilder(Header + "\n");
        for (int i = 0; i < n; i++)
        {
            double ft = pauseMs is double p && i == n / 2 ? p : frameMs;
            string name = switchTo != null && i >= n / 2 ? switchTo : app;
            sb.Append(name).Append(",1234,DXGI,Flip,").Append(ft.ToString("0.###", CultureInfo.InvariantCulture)).Append(",9\n");
        }
        return sb.ToString();
    }

    private static List<double> ReadCsv(string csv, out string firstApp, out string lastApp)
    {
        var parser = PresentMonCsvParser.FromHeader(Header)!;
        var frames = new List<double>();
        firstApp = ""; lastApp = "";
        foreach (string line in csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            Assert.True(parser.TryParse(line, out var f, out _));
            frames.Add(f.MsBetweenPresents);
            string app = parser.Application(line) ?? "";
            if (firstApp.Length == 0) firstApp = app;
            lastApp = app;
        }
        return frames;
    }

    [Fact]
    public void Captura_de_29_98_s_e_recusada_por_ser_curta()
    {
        var frames = ReadCsv(Csv(29.98), out _, out _);
        var check = BenchLabFlow.CheckCapture(32, frames, "CS2", "CS2");
        Assert.False(check.Accepted);
        Assert.Contains("curta", check.Reason);
        Assert.Equal(29.98, check.UsefulSeconds, 3);
    }

    [Fact]
    public void Captura_de_30_s_exatos_e_aceita_sem_recorte()
    {
        var frames = ReadCsv(Csv(30), out _, out _);
        var check = BenchLabFlow.CheckCapture(32, frames, "CS2", "CS2");
        Assert.True(check.Accepted);
        Assert.Equal(3000, check.Frames.Count);
        Assert.Equal(30, check.UsefulSeconds, 3);
        Assert.Equal(32, check.RequestedSeconds, 1);
    }

    [Fact]
    public void Captura_de_31_s_e_recortada_para_30_s_uteis_nos_dois_lados()
    {
        var framesA = ReadCsv(Csv(31), out _, out _);
        var framesB = ReadCsv(Csv(31), out _, out _);
        var a = BenchLabFlow.CheckCapture(32, framesA, "CS2", "CS2");
        var b = BenchLabFlow.CheckCapture(32, framesB, "CS2", "CS2");
        Assert.True(a.Accepted);
        Assert.True(b.Accepted);
        Assert.Equal(3000, a.Frames.Count);
        Assert.Equal(a.Frames.Count, b.Frames.Count);
        Assert.InRange(a.UsefulSeconds, 30, 30.05);
        Assert.Equal(a.UsefulSeconds, b.UsefulSeconds, 3);
        Assert.True(a.Frames.Sum() < framesA.Sum());
    }

    [Fact]
    public void Pausa_e_troca_de_jogo_no_csv_sao_recusadas()
    {
        var paused = ReadCsv(Csv(31, pauseMs: 1500), out _, out _);
        var pauseCheck = BenchLabFlow.CheckCapture(32, paused, "CS2", "CS2");
        Assert.False(pauseCheck.Accepted);
        Assert.Contains("Pausa", pauseCheck.Reason);

        var switched = ReadCsv(Csv(31, switchTo: "Forza"), out string start, out string end);
        Assert.Equal("CS2", start);
        Assert.Equal("Forza", end);
        var switchCheck = BenchLabFlow.CheckCapture(32, switched, start, end);
        Assert.False(switchCheck.Accepted);
        Assert.Contains("mudou", switchCheck.Reason);
    }

    [Theory]
    [InlineData(30, 30)]
    [InlineData(30.02, 31)]
    [InlineData(4, 5)]
    [InlineData(900, 600)]
    public void PresentMon_arredonda_duracao_para_cima_nunca_encurta_a_margem(double requested, int expected)
    {
        Assert.Equal(expected, PresentMonTool.CaptureSeconds(TimeSpan.FromSeconds(requested)));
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
