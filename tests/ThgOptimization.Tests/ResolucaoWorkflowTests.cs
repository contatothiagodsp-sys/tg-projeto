using System.Diagnostics;
using System.IO;
using System.Text;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>
/// L-036: build comum e publicação usam a mesma disciplina de resolução — Cargo sempre em modo bloqueado,
/// versões resolvidas no resumo e somas geradas a partir dos nomes efetivamente empacotados por canal.
/// </summary>
public class ResolucaoWorkflowTests
{
    private static readonly string[] Workflows = { "build.yml", "publicar.yml", "instalador.yml", "medir.yml" };

    private const string Props = "<Project><PropertyGroup><Version>3.2.1</Version></PropertyGroup></Project>";

    private const string CargoToml = """
    [package]
    name = "ThgAgent"
    version = "3.2.1"

    [dependencies]
    serde = { version = "1", features = ["derive"] }
    serde_json = "1"

    [dependencies.windows]
    version = "0.62.2"
    """;

    private const string CargoLock = """
    version = 4

    [[package]]
    name = "ThgAgent"
    version = "3.2.1"

    [[package]]
    name = "itoa"
    version = "1.0.19"

    [[package]]
    name = "serde"
    version = "1.0.230"

    [[package]]
    name = "serde_json"
    version = "1.0.157"

    [[package]]
    name = "windows"
    version = "0.62.2"
    """;

    private const string Assets = """
    {
      "version": 3,
      "libraries": {
        "Avalonia/11.3.0": { "type": "package" },
        "Serilog/4.2.0": { "type": "package" },
        "ThgOptimization.Core/1.0.0": { "type": "project" }
      }
    }
    """;

    private static string Workflow(string nome) =>
        File.ReadAllText(Path.Combine(RepoText.Root, ".github", "workflows", nome));

    private static string Script(string nome) => Path.Combine(RepoText.Root, ".github", "scripts", nome);

    [Fact]
    public void Cargo_test_e_build_usam_locked_em_todos_os_workflows()
    {
        foreach (string nome in Workflows)
        {
            var linhas = Workflow(nome)
                .Split('\n')
                .Where(l => l.Contains("cargo test", StringComparison.Ordinal) || l.Contains("cargo build", StringComparison.Ordinal))
                .ToArray();
            Assert.NotEmpty(linhas);
            foreach (string linha in linhas)
                Assert.Contains("--locked", linha);
        }
    }

    [Fact]
    public void Workflows_emitem_versoes_resolvidas_e_fixam_as_ferramentas()
    {
        foreach (string nome in Workflows)
        {
            string wf = Workflow(nome);
            Assert.Contains("resumo-resolucao.ps1", wf);
            Assert.Contains("-VerificarBloqueado", wf);
            Assert.Contains("-CompararCom", wf);
        }

        foreach (string nome in new[] { "build.yml", "instalador.yml", "publicar.yml" })
        {
            string wf = Workflow(nome);
            Assert.Contains("ferramentas.json", wf);
            foreach (string linha in wf.Split('\n'))
            {
                if (linha.Contains("choco install innosetup", StringComparison.Ordinal))
                    Assert.Contains("--version", linha);
                if (linha.Contains("dotnet tool install --global CycloneDX", StringComparison.Ordinal))
                    Assert.Contains("--version", linha);
            }
        }
    }

    [Fact]
    public void Duas_leituras_do_mesmo_sha_resolvem_as_mesmas_versoes()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l036-").FullName;
        try
        {
            CreateResolutionFixture(dir);

            var (c1, o1) = RunScript("resumo-resolucao.ps1", dir, "-VerificarBloqueado", "-SemFerramentas");
            var (c2, o2) = RunScript("resumo-resolucao.ps1", dir, "-VerificarBloqueado", "-SemFerramentas");
            Assert.True(c1 == 0, o1);
            Assert.True(c2 == 0, o2);
            Assert.Equal(o1, o2);

            string lockPath = Path.Combine(dir, "agent-rs", "Cargo.lock");
            File.WriteAllText(lockPath, CargoLock.Replace("version = \"1.0.19\"", "version = \"1.0.20\""));
            var (c3, o3) = RunScript("resumo-resolucao.ps1", dir, "-VerificarBloqueado", "-SemFerramentas");
            Assert.True(c3 == 0, o3);
            Assert.Contains("CARGO pacote=itoa versao=1.0.20", o3);
            Assert.NotEqual(o1, o3);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Modo_bloqueado_recusa_manifesto_alterado_sem_lock()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l036-").FullName;
        try
        {
            CreateResolutionFixture(dir);

            string tomlPath = Path.Combine(dir, "agent-rs", "Cargo.toml");
            File.WriteAllText(tomlPath, CargoToml.Replace(
                "serde_json = \"1\"",
                "serde_json = \"1\"\ncrate-nova = \"1\""));

            var (c1, o1) = RunScript("resumo-resolucao.ps1", dir, "-VerificarBloqueado", "-SemFerramentas");
            Assert.True(c1 != 0, o1);
            Assert.Contains("modo bloqueado", o1);
            Assert.Contains("crate-nova", o1);

            string lockPath = Path.Combine(dir, "agent-rs", "Cargo.lock");
            File.AppendAllText(lockPath, "\n[[package]]\nname = \"crate-nova\"\nversion = \"1.0.0\"\n");
            var (c2, o2) = RunScript("resumo-resolucao.ps1", dir, "-VerificarBloqueado", "-SemFerramentas");
            Assert.True(c2 == 0, o2);
            Assert.Contains("CARGO pacote=crate-nova versao=1.0.0", o2);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Inventario_combinado_tem_componente_rust_e_pacotes_nuget()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l036-").FullName;
        try
        {
            CreateResolutionFixture(dir);

            var (code, output) = RunScript("resumo-resolucao.ps1", dir, "-SemFerramentas");
            Assert.True(code == 0, output);
            Assert.Contains("CARGO pacote=ThgAgent versao=3.2.1", output);
            Assert.Contains("CARGO pacote=windows versao=0.62.2", output);
            Assert.Contains("NUGET pacote=Avalonia versao=11.3.0", output);
            Assert.Contains("INVENTARIO ecossistemas=cargo,dotnet", output);
            Assert.Contains("rust=ThgAgent", output);
            Assert.DoesNotContain("ThgOptimization.Core/", output);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Somas_seguem_os_nomes_empacotados_por_canal()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l036-").FullName;
        try
        {
            CreatePackageFixture(dir);

            var estavel = RunSomas(dir, "estavel");
            Assert.True(estavel.Code == 0, estavel.Output);
            AssertSums(dir, new[]
            {
                "tHgOptimization-Setup-3.2.1.exe", "tHgOptimization-Setup.exe",
                "tHgOptimization-portatil.zip", "tHgOptimization.exe", "tHgOptimization-sbom.json",
            });

            var beta = RunSomas(dir, "beta");
            Assert.True(beta.Code == 0, beta.Output);
            AssertSums(dir, new[]
            {
                "tHgOptimization-Setup-3.2.1.exe", "tHgOptimization-portatil.zip", "tHgOptimization.exe",
            });

            var tag = RunSomas(dir, "tag");
            Assert.True(tag.Code == 0, tag.Output);
            AssertSums(dir, new[]
            {
                "tHgOptimization-Setup.exe", "tHgOptimization-portatil.zip",
                "tHgOptimization.exe", "tHgOptimization-sbom.json",
            });
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Somas_falham_quando_pacote_do_canal_falta()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l036-").FullName;
        try
        {
            CreatePackageFixture(dir);
            File.Delete(Path.Combine(dir, "tHgOptimization-portatil.zip"));

            var (code, output) = RunSomas(dir, "beta");
            Assert.True(code != 0, output);
            Assert.Contains("portatil", output);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Verificador_de_somas_recusa_nome_ausente_ou_inesperado_no_canal()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l036-").FullName;
        try
        {
            CreatePackageFixture(dir);
            string sumsPath = Path.Combine(dir, "SHA256SUMS.txt");
            string hash = new('a', 64);

            File.WriteAllLines(sumsPath, new[]
            {
                $"{hash}  tHgOptimization-Setup-3.2.1.exe",
                $"{hash}  tHgOptimization-portatil.zip",
                $"{hash}  tHgOptimization.exe",
                $"{hash}  tHgOptimization-Setup.exe",
            });
            var (codeExtra, outExtra) = RunScript("montar-somas.ps1", dir,
                "-Canal", "beta", "-Versao", "3.2.1", "-PastaDist", "dist", "-PastaRaiz", ".",
                "-SbomPath", Path.Combine("sbom", "tHgOptimization-sbom.json"), "-Saida", "SHA256SUMS.txt", "-ConferirSomente");
            Assert.True(codeExtra != 0, outExtra);
            Assert.Contains("inesperado", outExtra);

            File.WriteAllLines(sumsPath, new[]
            {
                $"{hash}  tHgOptimization-Setup-3.2.1.exe",
                $"{hash}  tHgOptimization-portatil.zip",
                $"{hash}  tHgOptimization.exe",
            });
            File.Delete(Path.Combine(dir, "tHgOptimization-portatil.zip"));
            var (codeFalta, outFalta) = RunScript("montar-somas.ps1", dir,
                "-Canal", "beta", "-Versao", "3.2.1", "-PastaDist", "dist", "-PastaRaiz", ".",
                "-SbomPath", Path.Combine("sbom", "tHgOptimization-sbom.json"), "-Saida", "SHA256SUMS.txt", "-ConferirSomente");
            Assert.True(codeFalta != 0, outFalta);
            Assert.Contains("ausente", outFalta);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void CreateResolutionFixture(string dir)
    {
        Directory.CreateDirectory(Path.Combine(dir, "agent-rs"));
        Directory.CreateDirectory(Path.Combine(dir, "src", "App", "obj"));
        File.WriteAllText(Path.Combine(dir, "Directory.Build.props"), Props);
        File.WriteAllText(Path.Combine(dir, "agent-rs", "Cargo.toml"), CargoToml);
        File.WriteAllText(Path.Combine(dir, "agent-rs", "Cargo.lock"), CargoLock);
        File.WriteAllText(Path.Combine(dir, "src", "App", "obj", "project.assets.json"), Assets);
    }

    private static void CreatePackageFixture(string dir)
    {
        Directory.CreateDirectory(Path.Combine(dir, "dist"));
        Directory.CreateDirectory(Path.Combine(dir, "sbom"));
        foreach (string arquivo in new[]
                 {
                     Path.Combine(dir, "dist", "tHgOptimization.exe"),
                     Path.Combine(dir, "dist", "tHgOptimization-Setup-3.2.1.exe"),
                     Path.Combine(dir, "dist", "tHgOptimization-Setup.exe"),
                     Path.Combine(dir, "tHgOptimization-portatil.zip"),
                     Path.Combine(dir, "sbom", "tHgOptimization-sbom.json"),
                 })
        {
            File.WriteAllBytes(arquivo, Encoding.UTF8.GetBytes("fixture"));
        }
    }

    private static (int Code, string Output) RunSomas(string dir, string canal) =>
        RunScript("montar-somas.ps1", dir,
            "-Canal", canal, "-Versao", "3.2.1", "-PastaDist", "dist", "-PastaRaiz", ".",
            "-SbomPath", Path.Combine("sbom", "tHgOptimization-sbom.json"), "-Saida", "SHA256SUMS.txt");

    private static void AssertSums(string dir, string[] expected)
    {
        var linhas = File.ReadAllLines(Path.Combine(dir, "SHA256SUMS.txt"));
        Assert.NotEmpty(linhas);
        var nomes = new List<string>();
        foreach (string linha in linhas)
        {
            var m = System.Text.RegularExpressions.Regex.Match(linha, @"^[0-9a-f]{64}  (\S+)$");
            Assert.True(m.Success, linha);
            nomes.Add(m.Groups[1].Value);
        }
        Assert.Equal(
            expected.OrderBy(n => n, StringComparer.Ordinal),
            nomes.OrderBy(n => n, StringComparer.Ordinal));
    }

    private static (int Code, string Output) RunScript(string scriptName, string workDir, params string[] args)
    {
        string path = Script(scriptName);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Script ausente: {path}");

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
        psi.Environment.Remove("PSModulePath");
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(path);
        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        using var p = Process.Start(psi)!;
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(60_000), $"{scriptName} não terminou");
        return (p.ExitCode, stdout + "\n" + stderr);
    }
}
