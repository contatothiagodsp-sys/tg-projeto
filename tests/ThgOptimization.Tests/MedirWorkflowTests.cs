using System.Diagnostics;
using System.Globalization;
using System.IO;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>L-032: o medir.yml precisa reportar 55 s e 90 s, app e agente, e se o agente estava ativo.</summary>
public class MedirWorkflowTests
{
    private static string Workflow() => File.ReadAllText(Path.Combine(RepoText.Root, ".github", "workflows", "medir.yml"));
    private static string ScriptPath() => Path.Combine(RepoText.Root, ".github", "scripts", "measure-summary.ps1");

    [Fact]
    public void Workflow_reports_55s_and_90s_for_app_and_agent_with_agent_state()
    {
        string wf = Workflow();
        Assert.Contains("$t55 = 55", wf);
        Assert.Contains("$t90 = 90", wf);
        Assert.Contains("AMOSTRA t=55s", wf);
        Assert.Contains("AMOSTRA t=90s", wf);
        Assert.Contains("app_privada_mb=", wf);
        Assert.Contains("agente_privada_mb=", wf);
        Assert.Contains("agente_ativo=", wf);
        Assert.Contains("CPU ", wf);
        Assert.Contains("app_pct=", wf);
        Assert.Contains("agente_pct=", wf);
        Assert.Contains("soma_pct=", wf);
        Assert.Contains("status=ausente", wf);
    }

    [Fact]
    public void Workflow_captures_each_round_log_before_next_cleanup_and_checks_sha()
    {
        string wf = Workflow();
        Assert.Contains("git rev-parse HEAD", wf);
        Assert.Contains("924264c", wf);
        Assert.Contains("medidas", wf);
        Assert.Contains("Copy-Item", wf);
        Assert.Contains("sha=$sha", wf);
        Assert.Contains("measure-summary.ps1", wf);
        Assert.Contains("-LogDir medidas", wf);
        Assert.Contains("-ExpectedRounds 3", wf);
        Assert.Contains("Get-FileHash", wf);
        Assert.DoesNotContain("O que o app registrou na última rodada", wf);
    }

    [Fact]
    public void Summary_reprocesses_fixture_with_agent_and_reports_stats_and_sha()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l032-").FullName;
        try
        {
            // base sem agente, novo com agente, fixa e extra presentes: os quatro rótulos entram no resumo.
            WriteRound(dir, "base", 1, "latest", 100, 0, false, 0.4, 0, 1200);
            WriteRound(dir, "base", 2, "latest", 100, 0, false, 0.4, 0, 1200);
            WriteRound(dir, "base", 3, "latest", 100, 0, false, 0.4, 0, 1200);
            WriteRound(dir, "novo", 1, "abc1234", 109, 14, true, 0.5, 0.2, 1270);
            WriteRound(dir, "novo", 2, "abc1234", 109, 14, true, 0.5, 0.2, 1270);
            WriteRound(dir, "novo", 3, "abc1234", 108, 14, true, 0.6, 0.2, 1290);
            WriteRound(dir, "fixa", 1, "924264c", 120, 0, false, 0.3, 0, 1100);
            WriteRound(dir, "fixa", 2, "924264c", 120, 0, false, 0.3, 0, 1100);
            WriteRound(dir, "fixa", 3, "924264c", 120, 0, false, 0.3, 0, 1100);
            WriteRound(dir, "c-1234abcd", 1, "1234abcd", 111, 12, true, 0.7, 0.1, 1300);
            WriteRound(dir, "c-1234abcd", 2, "1234abcd", 111, 12, true, 0.7, 0.1, 1300);
            WriteRound(dir, "c-1234abcd", 3, "1234abcd", 111, 12, true, 0.7, 0.1, 1300);

            var (code, output) = RunSummary(dir);
            Assert.Equal(0, code);

            Assert.Contains("rotulo=novo", output);
            Assert.Contains("n_esperado=3", output);
            Assert.Contains("n_observado=3", output);
            Assert.Contains("app_mediana=109", output);
            Assert.Contains("app_dispersao=1", output);
            Assert.Contains("app_moda=109", output);
            Assert.Contains("agente_mediana=14", output);
            Assert.Contains("agente_ativo=sim", output);
            Assert.Contains("modo_execucao=com_agente", output);
            Assert.Contains("sha=abc1234", output);
            Assert.Contains("sha_status=ok", output);
            Assert.Contains("rotulo=fixa", output);
            Assert.Contains("sha=924264c", output);
            Assert.Contains("rotulo=c-1234abcd", output);
            Assert.Contains("sha=1234abcd", output);
            Assert.Contains("rotulo=base", output);
            Assert.Contains("modo_execucao=sem_agente", output);
            Assert.Contains("status=avaliado", output);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Summary_marks_missing_round_and_absent_sample_without_approving_meta()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l032-").FullName;
        try
        {
            WriteRound(dir, "novo", 1, "abc1234", 109, 14, true, 0.5, 0.2, 1270);
            WriteRound(dir, "novo", 2, "abc1234", 109, 0, true, 0.5, 0.2, 1270, missing90: true);
            // rodada 3 não existe: n observado fica abaixo do previsto.
            WriteRound(dir, "fixa", 1, "924264c", 120, 0, false, 0.3, 0, 1100);
            WriteRound(dir, "fixa", 2, "924264c", 120, 0, false, 0.3, 0, 1100);
            WriteRound(dir, "fixa", 3, "924264c", 120, 0, false, 0.3, 0, 1100);

            var (code, output) = RunSummary(dir);
            Assert.Equal(0, code);

            Assert.Contains("rotulo=novo", output);
            Assert.Contains("n_esperado=3", output);
            Assert.Contains("n_observado=2", output);
            Assert.Contains("rodadas_ausentes=3", output);
            Assert.Contains("amostras_ausentes=1", output);
            Assert.Contains("status=inconclusivo", output);
            foreach (string line in output.Split('\n'))
            {
                if (line.Contains("META novo", StringComparison.Ordinal))
                {
                    Assert.Contains("inconclusivo", line);
                    Assert.DoesNotContain("cumpre", line);
                }
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Summary_never_labels_absence_of_agent_as_test_with_agent()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l032-").FullName;
        try
        {
            WriteRound(dir, "portatil", 1, "abc1234", 100, 0, false, 0.4, 0, 1200);
            WriteRound(dir, "portatil", 2, "abc1234", 100, 0, false, 0.4, 0, 1200);
            WriteRound(dir, "portatil", 3, "abc1234", 100, 0, false, 0.4, 0, 1200);

            var (code, output) = RunSummary(dir);
            Assert.Equal(0, code);

            Assert.Contains("rotulo=portatil", output);
            Assert.Contains("modo_execucao=sem_agente", output);
            Assert.Contains("agente_ativo=nao", output);
            Assert.DoesNotContain("modo_execucao=com_agente", output);
            Assert.DoesNotContain("teste com agente", output, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void WriteRound(string dir, string rotulo, int rodada, string sha, int app55, int agente55, bool agenteAtivo,
        double cpuApp, double cpuAgente, int pintura, bool missing90 = false)
    {
        string pasta = Path.Combine(dir, rotulo);
        Directory.CreateDirectory(pasta);
        int app90 = app55;
        var lines = new List<string>
        {
            $"RODADA rotulo={rotulo} rodada={rodada} sha={sha} versao=teste",
            SampleLine("55s", app55, agente55, agenteAtivo),
        };
        if (missing90)
            lines.Add($"AMOSTRA t=90s ts=2026-12-14T12:01:30.000Z status=ausente motivo=processo_encerrado");
        else
            lines.Add(SampleLine("90s", app90, agente55, agenteAtivo));
        double soma = cpuApp + cpuAgente;
        lines.Add($"CPU janela_s=30 app_pct={F(cpuApp)} agente_pct={F(cpuAgente)} soma_pct={F(soma)}");
        lines.Add(pintura > 0 ? $"PINTURA ms={pintura}" : "PINTURA status=ausente");
        File.WriteAllLines(Path.Combine(pasta, $"rodada-{rodada}.log"), lines);
    }

    private static string SampleLine(string t, int appMb, int agenteMb, bool agenteAtivo)
    {
        int agentes = agenteAtivo ? 1 : 0;
        return $"AMOSTRA t={t} ts=2026-12-14T12:00:00.000Z app_privada_mb={appMb} app_ws_mb={appMb + 10} " +
               $"agentes={agentes} agente_ativo={(agenteAtivo ? "sim" : "nao")} agente_privada_mb={agenteMb} agente_ws_mb={agenteMb + 4}";
    }

    private static string F(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static (int Code, string Output) RunSummary(string logDir)
    {
        if (!File.Exists(ScriptPath()))
            throw new FileNotFoundException($"Script de resumo ausente: {ScriptPath()}");

        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(ScriptPath());
        psi.ArgumentList.Add("-LogDir");
        psi.ArgumentList.Add(logDir);
        psi.ArgumentList.Add("-ExpectedRounds");
        psi.ArgumentList.Add("3");

        using var p = Process.Start(psi)!;
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(30_000));
        return (p.ExitCode, stdout + "\n" + stderr);
    }
}
