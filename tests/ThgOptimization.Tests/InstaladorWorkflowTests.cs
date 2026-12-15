using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Probe = ThgOptimization.InstallerDataProbe.InstallerDataProbe;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>L-033: o teste do instalador confere o conteúdo lógico da fixture antes e depois, não só a existência dos arquivos.</summary>
public class InstaladorWorkflowTests
{
    private static string WorkflowPath() => Path.Combine(RepoText.Root, ".github", "workflows", "instalador.yml");
    private static string ValidatorPath() => Path.Combine(RepoText.Root, ".github", "scripts", "conferir-dados-instalador.ps1");
    private static string FixturePath() => Path.Combine(RepoText.Root, ".github", "scripts", "instalador-dados-fixture.json");

    private const string FixtureJson = """
    {
      "preferencia": { "ThemeMode": "dark", "OverlayCorner": "BR", "LightMaxFps": 17 },
      "sessao": { "Start": "2026-01-02T03:04:05Z", "Game": "Jogo Sintetico", "Minutes": 12.5, "AvgFps": 60, "Low1Fps": 45, "AfterTurbo": false },
      "original": { "chave": "sec.sintetico.teste", "valor": "valor-original-sintetico" }
    }
    """;

    private const string SnapshotBom = """
    {
      "preferencia": { "ThemeMode": "dark", "OverlayCorner": "BR", "LightMaxFps": 17 },
      "sessao": [ { "Start": "2026-01-02T03:04:05Z", "Game": "Jogo Sintetico", "Minutes": 12.5, "AvgFps": 60, "Low1Fps": 45, "AfterTurbo": false } ],
      "original": { "sec.sintetico.teste": "valor-original-sintetico" }
    }
    """;

    private const string SnapshotPadrao = """
    {
      "preferencia": { "ThemeMode": "system", "OverlayCorner": "TL", "LightMaxFps": 30 },
      "sessao": [],
      "original": {}
    }
    """;

    [Fact]
    public void Workflow_grava_fixture_confer_e_le_antes_e_depois_sem_so_testar_existencia()
    {
        string wf = File.ReadAllText(WorkflowPath());
        Assert.Contains(".github/scripts/InstallerDataProbe/InstallerDataProbe.csproj", wf);
        Assert.Contains("instalador-dados-fixture.json", wf);
        Assert.Contains("conferir-dados-instalador.ps1", wf);
        Assert.Contains("& $sonda semear $pastaDados $fixture", wf);
        Assert.Contains("& $sonda ler $pastaDados $antesJson", wf);
        Assert.Contains("& $sonda ler $pastaDados $depoisJson", wf);
        Assert.Contains("-Fixture $fixture -Antes $antesJson -Depois $depoisJson", wf);
        Assert.DoesNotContain("Test-Path $config", wf);
        Assert.DoesNotContain("$configAntes", wf);
        Assert.Contains("(Versao) -eq $novaVersao -and $novaVersao -eq (Get-Item dist-app\\tHgOptimization.exe).VersionInfo.ProductVersion", wf);
        Assert.Contains("Confere ((Get-FileHash (Join-Path $app 'ThgAgent.exe') -Algorithm SHA256).Hash -eq (Get-FileHash dist-app\\ThgAgent.exe -Algorithm SHA256).Hash)", wf);

        int semear = wf.IndexOf("& $sonda semear", StringComparison.Ordinal);
        int abrirBase = wf.IndexOf("Start-Process $exe", StringComparison.Ordinal);
        int lerAntes = wf.IndexOf("& $sonda ler $pastaDados $antesJson", StringComparison.Ordinal);
        int atualizar = wf.IndexOf("== 3. Atualização", StringComparison.Ordinal);
        int lerDepois = wf.IndexOf("& $sonda ler $pastaDados $depoisJson", StringComparison.Ordinal);
        int validar = wf.IndexOf("-Fixture $fixture -Antes $antesJson -Depois $depoisJson", StringComparison.Ordinal);
        Assert.True(semear >= 0 && semear < abrirBase);
        Assert.True(lerAntes > abrirBase && lerAntes < atualizar);
        Assert.True(lerDepois > atualizar && lerDepois < validar);
    }

    [Fact]
    public void Fixture_tem_preferencia_sessao_e_original()
    {
        Assert.True(File.Exists(FixturePath()), $"Fixture ausente: {FixturePath()}");
        string fixture = File.ReadAllText(FixturePath());
        Assert.Contains("\"preferencia\"", fixture);
        Assert.Contains("\"sessao\"", fixture);
        Assert.Contains("\"original\"", fixture);
        Assert.Contains("ThemeMode", fixture);
        Assert.Contains("Jogo Sintetico", fixture);
        Assert.Contains("sec.sintetico.teste", fixture);
    }

    [Fact]
    public void Validador_falha_quando_dados_existem_mas_foram_recriados_padrao()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l033-").FullName;
        try
        {
            string fx = Path.Combine(dir, "fixture.json");
            string antes = Path.Combine(dir, "antes.json");
            string depois = Path.Combine(dir, "depois.json");
            File.WriteAllText(fx, FixtureJson);
            File.WriteAllText(antes, SnapshotBom);
            File.WriteAllText(depois, SnapshotPadrao);

            var (code, output) = RunValidator(fx, antes, depois);
            Assert.NotEqual(0, code);
            Assert.Contains("FALHOU", output);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Validador_falha_sem_fixture_ou_com_snapshot_ausente()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l033-").FullName;
        try
        {
            string fx = Path.Combine(dir, "fixture.json");
            string antes = Path.Combine(dir, "antes.json");
            string depois = Path.Combine(dir, "depois.json");
            File.WriteAllText(fx, FixtureJson);
            File.WriteAllText(depois, SnapshotBom);
            File.WriteAllText(antes, SnapshotPadrao);

            var (code, output) = RunValidator(fx, antes, depois);
            Assert.NotEqual(0, code);
            Assert.Contains("FALHOU", output);

            var (code2, output2) = RunValidator(fx, Path.Combine(dir, "nao-existe.json"), depois);
            Assert.NotEqual(0, code2);
            Assert.Contains("FALHOU", output2);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Validador_aceita_mesmo_conteudo_logico_com_bytes_diferentes()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l033-").FullName;
        try
        {
            string fx = Path.Combine(dir, "fixture.json");
            string antes = Path.Combine(dir, "antes.json");
            string depois = Path.Combine(dir, "depois.json");
            File.WriteAllText(fx, FixtureJson);
            File.WriteAllText(antes, SnapshotBom);
            File.WriteAllText(depois, """
            {"original":{"sec.sintetico.teste":"valor-original-sintetico"},
             "sessao":[{"AfterTurbo":false,"Low1Fps":45,"AvgFps":60,"Minutes":12.5,"Game":"Jogo Sintetico","Start":"2026-01-02T03:04:05Z","Extra":"ignorado"}],
             "preferencia":{"LightMaxFps":17,"OverlayCorner":"BR","ThemeMode":"dark","Outra":"mantida"}}
            """);

            var (code, output) = RunValidator(fx, antes, depois);
            Assert.Equal(0, code);
            Assert.Contains("OK", output);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Sonda_regrava_mesmo_conteudo_logico_com_bytes_diferentes_e_validador_aceita()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l033-").FullName;
        try
        {
            string pasta = Path.Combine(dir, "dados");
            Probe.Seed(pasta, FixturePath());
            string antes = Probe.ReadLogical(pasta);
            byte[] hashSettings = SHA256.HashData(File.ReadAllBytes(Path.Combine(pasta, "settings.json")));
            byte[] hashBackups = SHA256.HashData(File.ReadAllBytes(Path.Combine(pasta, "backups.json")));
            byte[] hashSessions = SHA256.HashData(File.ReadAllBytes(Path.Combine(pasta, "sessions.json")));

            Probe.Seed(pasta, FixturePath());
            Assert.False(hashSettings.SequenceEqual(SHA256.HashData(File.ReadAllBytes(Path.Combine(pasta, "settings.json")))));
            Assert.False(hashBackups.SequenceEqual(SHA256.HashData(File.ReadAllBytes(Path.Combine(pasta, "backups.json")))));
            Assert.False(hashSessions.SequenceEqual(SHA256.HashData(File.ReadAllBytes(Path.Combine(pasta, "sessions.json")))));
            string depois = Probe.ReadLogical(pasta);
            Assert.Equal(antes, depois);

            string antesJson = Path.Combine(dir, "antes.json");
            string depoisJson = Path.Combine(dir, "depois.json");
            File.WriteAllText(antesJson, antes);
            File.WriteAllText(depoisJson, depois);
            var (code, output) = RunValidator(FixturePath(), antesJson, depoisJson);
            Assert.Equal(0, code);
            Assert.Contains("OK", output);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static (int Code, string Output) RunValidator(string fixture, string antes, string depois)
    {
        if (!File.Exists(ValidatorPath()))
            throw new FileNotFoundException($"Validador ausente: {ValidatorPath()}");

        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(ValidatorPath());
        psi.ArgumentList.Add("-Fixture");
        psi.ArgumentList.Add(fixture);
        psi.ArgumentList.Add("-Antes");
        psi.ArgumentList.Add(antes);
        psi.ArgumentList.Add("-Depois");
        psi.ArgumentList.Add(depois);

        using var p = Process.Start(psi)!;
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(30_000));
        return (p.ExitCode, stdout + "\n" + stderr);
    }
}
