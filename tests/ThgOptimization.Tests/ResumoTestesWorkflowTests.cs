using System.Diagnostics;
using System.IO;
using System.Text;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>
/// L-048: o resumo de testes lê todos os arquivos .trx gerados, imprime os totais por arquivo
/// e aponta separadamente um relatório esperado que não foi gerado.
/// </summary>
public class ResumoTestesWorkflowTests
{
    private static string Workflow(string nome) =>
        File.ReadAllText(Path.Combine(RepoText.Root, ".github", "workflows", nome));

    [Fact]
    public void Build_usa_o_resumidor_com_todos_os_relatorios_e_sem_cortar_no_primeiro()
    {
        string build = Workflow("build.yml");
        Assert.Contains("resumo-testes.ps1", build);
        Assert.DoesNotContain("Select-Object -First 1", build);
    }

    [Fact]
    public void Resumo_lista_os_dois_trx_em_ordem_invertida()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l048-").FullName;
        try
        {
            string resultados = Path.Combine(dir, "TestResults");
            Directory.CreateDirectory(resultados);

            File.WriteAllText(Path.Combine(resultados, "avaliacao-ui.trx"), Trx(
                counters: """total="3" executed="2" passed="2" failed="0" """,
                results: """
                <UnitTestResult testName="Ui.Teste.Valido" outcome="Passed" />
                <UnitTestResult testName="Ui.Teste.Ignorado" outcome="NotExecuted" />
                """));
            File.WriteAllText(Path.Combine(resultados, "testes.trx"), Trx(
                counters: """total="2" executed="2" passed="1" failed="1" """,
                results: """
                <UnitTestResult testName="Core.Teste.Valido" outcome="Passed" />
                <UnitTestResult testName="Core.Teste.Quebrado" outcome="Failed" />
                """));

            var (code, output) = RunScript(dir, "TestResults", "testes.trx,avaliacao-ui.trx");
            Assert.Equal(0, code);
            Assert.Contains("TESTES [testes.trx] total=2 executados=2 aprovados=1 reprovados=1 ignorados=0", output);
            Assert.Contains("TESTES [avaliacao-ui.trx] total=3 executados=2 aprovados=2 reprovados=0 ignorados=1", output);
            Assert.Contains("NAO-APROVADO [testes.trx / Failed] Core.Teste.Quebrado", output);
            Assert.Contains("NAO-APROVADO [avaliacao-ui.trx / NotExecuted] Ui.Teste.Ignorado", output);
            Assert.DoesNotContain("RELATORIO-AUSENTE", output);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Resumo_distingue_relatorio_ausente_de_sem_resultado()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l048-").FullName;
        try
        {
            string resultados = Path.Combine(dir, "TestResults");
            Directory.CreateDirectory(resultados);
            File.WriteAllText(Path.Combine(resultados, "testes.trx"), Trx(
                counters: """total="1" executed="1" passed="1" failed="0" """,
                results: """<UnitTestResult testName="Core.Teste.Valido" outcome="Passed" />"""));

            var (code, output) = RunScript(dir, "TestResults", "testes.trx,avaliacao-ui.trx");
            Assert.Equal(0, code);
            Assert.Contains("TESTES [testes.trx]", output);
            Assert.Contains("RELATORIO-AUSENTE [avaliacao-ui.trx]", output);
            Assert.DoesNotContain("Sem resultado de testes.", output);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static string Trx(string counters, string results) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <Results>
            {results}
          </Results>
          <ResultSummary outcome="Completed">
            <Counters {counters} />
          </ResultSummary>
        </TestRun>
        """;

    private static (int Code, string Output) RunScript(string workDir, string pasta, string esperados)
    {
        string script = Path.Combine(RepoText.Root, ".github", "scripts", "resumo-testes.ps1");
        if (!File.Exists(script))
            throw new FileNotFoundException($"Script ausente: {script}");

        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(script);
        psi.ArgumentList.Add("-PastaResultados");
        psi.ArgumentList.Add(pasta);
        psi.ArgumentList.Add("-Esperados");
        psi.ArgumentList.Add(esperados);

        using var p = Process.Start(psi)!;
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(30_000), "resumo-testes.ps1 não terminou");
        return (p.ExitCode, stdout + "\n" + stderr);
    }
}
