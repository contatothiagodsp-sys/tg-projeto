using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Diagnostics;
using ThgOptimization.Core.Intelligence;

namespace ThgOptimization.Tests;

/// <summary>Fase 2: travamentos, verificação pós-driver, tendência por jogo, gargalo em CSV, latência e relatório do sistema.</summary>
public class CrashDoctorTests
{
    private static readonly DateTime T = new(2026, 12, 1, 20, 0, 0);
    private static CrashEvent Shutdown(DateTime t, uint? code = null) => new(t, CrashEventKind.UnexpectedShutdown, code, "Kernel-Power", "41");
    private static CrashEvent Blue(DateTime t, uint code) => new(t, CrashEventKind.BugCheck, code, "WER", $"0x{code:X8}");
    private static CrashEvent Whea(DateTime t) => new(t, CrashEventKind.Whea, null, "WHEA-Logger", "WHEA 18");
    private static CrashEvent Tdr(DateTime t) => new(t, CrashEventKind.GpuReset, null, "Display", "4101");

    [Theory]
    [InlineData("0x00000124 (0x0000000000000000, 0xffffb00f, 0, 0)", 0x124u)]
    [InlineData("0x0000000a", 0xAu)]
    [InlineData("124", 0x124u)]
    public void Codigo_da_tela_azul_e_lido(string text, uint expected) => Assert.Equal(expected, CrashDoctor.ParseBugCheck(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sem código")]
    public void Codigo_invalido_vira_null(string? text) => Assert.Null(CrashDoctor.ParseBugCheck(text));

    [Fact]
    public void Sem_eventos_nada_a_relatar()
    {
        var r = CrashDoctor.Diagnose([], [], []);
        Assert.Empty(r.Incidents);
        Assert.Contains("Nenhum travamento", r.Headline);
    }

    [Fact]
    public void Erros_sem_queda_pedem_stress()
    {
        var r = CrashDoctor.Diagnose([Whea(T), Tdr(T)], [], []);
        Assert.Empty(r.Incidents);
        Assert.Contains("rode o stress", r.Headline);
    }

    [Fact]
    public void Kernel_power_e_tela_azul_da_mesma_queda_viram_um_incidente_com_whea_antes()
    {
        var events = new[] { Whea(T.AddHours(-3)), Whea(T.AddHours(-30)), Shutdown(T.AddMinutes(2), 0x124), Blue(T.AddMinutes(3), 0x124) };
        var r = CrashDoctor.Diagnose(events, [(T.AddMinutes(1), @"C:\Windows\Minidump\120126-01.dmp")], []);
        var i = Assert.Single(r.Incidents);
        Assert.Equal(CrashCategory.Hardware, i.Category);
        Assert.Equal(1, i.WheaBefore); // só as 24 h antes contam
        Assert.Equal("0x124", i.Code);
        Assert.EndsWith("120126-01.dmp", i.DumpFile);
        Assert.Contains("WHEA_UNCORRECTABLE_ERROR", i.Text);
    }

    [Fact]
    public void Desligamento_sem_tela_azul_e_sem_contexto_e_energia()
    {
        var r = CrashDoctor.Diagnose([Shutdown(T)], [], []);
        Assert.Equal(CrashCategory.Power, Assert.Single(r.Incidents).Category);
        Assert.Contains("energia", r.Headline);
    }

    [Fact]
    public void Desligamento_depois_de_queda_do_driver_de_video_e_gpu()
    {
        var r = CrashDoctor.Diagnose([Tdr(T.AddMinutes(-20)), Shutdown(T)], [], []);
        Assert.Equal(CrashCategory.Gpu, Assert.Single(r.Incidents).Category);
    }

    [Theory]
    [InlineData(0x101u, CrashCategory.CpuOc)]
    [InlineData(0x116u, CrashCategory.Gpu)]
    [InlineData(0x1Au, CrashCategory.Memory)]
    [InlineData(0xD1u, CrashCategory.Driver)]
    [InlineData(0x7Au, CrashCategory.Storage)]
    [InlineData(0xDEADu, CrashCategory.Unknown)]
    public void Codigos_conhecidos_tem_categoria(uint code, CrashCategory expected) =>
        Assert.Equal(expected, CrashDoctor.Explain(code, 0, 0).Category);

    [Fact]
    public void Erro_de_driver_com_whea_antes_aponta_o_hardware()
    {
        Assert.Equal(CrashCategory.Hardware, CrashDoctor.Explain(0xA, wheaBefore: 2, gpuBefore: 0).Category);
    }

    [Fact]
    public void Mudanca_logo_antes_da_primeira_queda_entra_no_relatorio_e_quedas_vem_da_mais_nova()
    {
        var changes = new[] { new PcChange(T.AddDays(-10), "coisa antiga"), new PcChange(T.AddHours(-5), "driver de vídeo trocado (1 → 2)") };
        var r = CrashDoctor.Diagnose([Shutdown(T), Shutdown(T.AddDays(2))], [], changes);
        Assert.Equal(2, r.Incidents.Count);
        Assert.True(r.Incidents[0].Time > r.Incidents[1].Time);
        Assert.Contains("driver de vídeo trocado", r.ChangeNote);
        Assert.Contains("5 hora(s)", r.ChangeNote);
        Assert.Contains("2 queda(s)", r.Text);
    }
}

public class DriverCheckTests
{
    private static readonly DateTime T = new(2026, 11, 1, 20, 0, 0);
    private static GameSessionRecord S(int day, string game, double low1, string driver, double minutes = 20) =>
        new(T.AddDays(day), game, minutes, low1 * 1.8, low1, false, Driver: driver);

    private static QuickValidationSnapshot Snap(double cpu) => new(T, "x", false, cpu, 50, 60, 70, 8000, 0.5, 0, 10, 0);

    [Fact]
    public void Troca_so_conta_com_as_duas_versoes()
    {
        Assert.True(DriverCheck.Changed("32.0.1", "32.0.2"));
        Assert.False(DriverCheck.Changed("32.0.1", "32.0.1"));
        Assert.False(DriverCheck.Changed(null, "32.0.2"));
        Assert.False(DriverCheck.Changed("32.0.1", null));
    }

    [Fact]
    public void Status_explica_cada_situacao()
    {
        Assert.Contains("Ainda não há medição", DriverCheck.Status(null, "2", null));
        Assert.Contains("mudou de 1 para 2", DriverCheck.Status("1", "2", Snap(100)));
        Assert.Contains("o mesmo", DriverCheck.Status("2", "2", Snap(100)));
    }

    [Fact]
    public void Jogo_que_perdeu_1_porcento_low_aparece_como_pior()
    {
        var sessions = new[]
        {
            S(0, "CS2", 200, "1"), S(1, "CS2", 210, "1"), S(5, "CS2", 150, "2"), S(6, "CS2", 160, "2"),
            S(0, "Forza", 80, "1"), S(5, "Forza", 82, "2"),
            S(0, "Curto", 80, "1"), S(5, "Curto", 10, "2", minutes: 1),
        };
        var deltas = DriverCheck.GameDeltas(sessions, "1", "2");
        Assert.Equal(2, deltas.Count);
        Assert.True(deltas[0].Worse);
        Assert.Equal("CS2", deltas[0].Game);
        Assert.False(deltas.Single(d => d.Game == "Forza").Worse);
        string text = DriverCheck.Report(Snap(100), Snap(90), deltas);
        Assert.Contains("PIOROU", text);
        Assert.Contains("DDU", text);
    }

    [Fact]
    public void Mudancas_conhecidas_vem_das_sessoes_e_das_acoes()
    {
        var sessions = new[] { S(0, "CS2", 200, "1"), S(3, "CS2", 200, "1"), S(5, "CS2", 200, "2") };
        var journal = new[]
        {
            new ActionRecord { ActionName = "Plano de energia", At = T.AddDays(4), Status = ActionStatus.Applied },
            new ActionRecord { ActionName = "Recusada", At = T.AddDays(4), Status = ActionStatus.Refused },
        };
        var changes = DriverCheck.KnownChanges(sessions, journal);
        Assert.Equal(2, changes.Count);
        Assert.Contains("ajuste automático: Plano de energia", changes[0].What);
        Assert.Contains("(1 → 2)", changes[1].What);
    }
}

public class GameTrendTests
{
    private static SessionSummary S(int daysAgo, double low1, bool outlier = false) =>
        new(DateTime.Today.AddDays(-daysAgo), "sig", 30) { Low1Fps = low1, AvgFps = low1 * 2, Outlier = outlier };

    [Fact]
    public void Poucas_sessoes_nao_dao_tendencia()
    {
        var t = GameTrend.Of("CS2", [S(0, 100), S(1, 100)]);
        Assert.Equal(TrendKind.NotEnoughData, t.Kind);
        Assert.Contains("a partir de 4", t.Text);
    }

    [Theory]
    [InlineData(120, TrendKind.Better)]
    [InlineData(80, TrendKind.Worse)]
    [InlineData(102, TrendKind.Stable)]
    public void Recentes_contra_anteriores(double recent, TrendKind expected)
    {
        var history = new[] { S(0, recent), S(1, recent), S(2, recent), S(3, 100), S(4, 100), S(5, 100), S(6, 999, outlier: true) };
        var t = GameTrend.Of("CS2", history);
        Assert.Equal(expected, t.Kind);
        Assert.Equal(6, t.Sessions);
        Assert.Equal(100, t.Low1Series[0]); // série da mais antiga para a mais nova
    }
}

public class GameLabTests
{
    private static PresentMonSummary Pm(double? display, double? pcl) =>
        new("cs2.exe", 1000, 30, 200, 150, 199, 0.9, 3, display, 2, pcl, "DXGI", "Hardware: Independent Flip", PresentMonLimit.Gpu);

    [Fact]
    public void Latencia_usa_os_marcadores_quando_existem()
    {
        Assert.Contains("Do clique à tela: 18.0", GameLab.LatencyText(Pm(30, 18)).Replace(',', '.'));
        Assert.Contains("Da CPU à tela", GameLab.LatencyText(Pm(30, null)));
        Assert.Contains("indisponível", GameLab.LatencyText(Pm(null, null)));
        Assert.Contains("Alta", GameLab.LatencyText(Pm(80, null)));
    }

    [Fact]
    public void Tempos_viram_instantes_e_captura_do_lab()
    {
        var ts = GameLab.Timestamps([10, 10, double.NaN, -1, 20]);
        Assert.Equal(new double[] { 0, 10, 20, 40 }, ts);
        var frames = Enumerable.Repeat(10.0, 3000).ToList();
        var s = GameLab.Session("CS2", DateTime.Now, frames, "Sem", "exp1", "A");
        Assert.InRange(s.AvgFps, 99, 101);
        Assert.Equal("A", s.Slot);
        Assert.Equal("exp1", s.ExperimentId);
    }

    [Fact]
    public void Gargalo_ao_vivo_vira_csv()
    {
        var session = new BottleneckSession { Duration = TimeSpan.FromMinutes(1) };
        session.Add(new LoadSample(98, 40, 60, "Core #2", 50, 40, 70, 65, false, 140.5), new DateTime(2026, 1, 1, 10, 0, 0));
        session.Add(new LoadSample(50, 90, 99, "Core, 3", null, 40, 70, 65, false, null), new DateTime(2026, 1, 1, 10, 0, 1));
        var lines = session.Csv().TrimEnd('\n').Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("hora,limite,fps", lines[0]);
        Assert.Equal("10:00:00,Gpu,140.5,98,40,60,Core #2,50,40,70,65", lines[1]);
        Assert.StartsWith("10:00:01,Cpu,,50,90,99,Core  3,,", lines[2]);
        Assert.Equal(Limiter.Cpu, session.Last);
    }
}

public class SystemReportTests
{
    [Fact]
    public void Relatorio_grava_html_sem_numero_de_serie()
    {
        var sys = new InfoNode { Header = "Placa-mãe" };
        sys.Children.Add(new InfoNode { Header = "Modelo", Value = "B650" });
        sys.Children.Add(new InfoNode { Header = "Número de série", Value = "ABC123SECRET" });
        var data = ReportBuilder.Collect([sys], [], [], [new BenchRecord(DateTime.Now, "cpu-mult", 1234, "1.234 pts")], "3.2.0");
        string folder = Path.Combine(Path.GetTempPath(), "thg-rel-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = ReportBuilder.Save(data, folder);
            string html = File.ReadAllText(path);
            Assert.Contains("B650", html);
            Assert.DoesNotContain("ABC123SECRET", html);
            Assert.Contains("1.234 pts", html);
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }
}
