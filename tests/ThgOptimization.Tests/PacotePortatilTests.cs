using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>L-035: o ZIP portátil não leva o agente; o LEIA-ME e a interface dizem o que fica indisponível sem ele.</summary>
public class PacotePortatilTests
{
    private static string WorkflowPath() => Path.Combine(RepoText.Root, ".github", "workflows", "publicar.yml");
    private static string ScriptPath() => Path.Combine(RepoText.Root, ".github", "scripts", "conferir-pacote-portatil.ps1");
    private static string LeiaMePath() => Path.Combine(RepoText.Root, "LEIA-ME.txt");

    [Fact]
    public void Workflow_monta_zip_portatil_so_com_app_e_leia_me_e_confere_o_indice()
    {
        string wf = File.ReadAllText(WorkflowPath());

        string? linhaZip = wf.Split('\n').FirstOrDefault(l => l.Contains("Compress-Archive", StringComparison.Ordinal));
        Assert.NotNull(linhaZip);
        Assert.Contains("dist/tHgOptimization.exe", linhaZip);
        Assert.Contains("dist/LEIA-ME.txt", linhaZip);
        Assert.DoesNotContain("ThgAgent", linhaZip);

        int compress = wf.IndexOf("Compress-Archive -Path dist/tHgOptimization.exe, dist/LEIA-ME.txt", StringComparison.Ordinal);
        int conferir = wf.IndexOf("conferir-pacote-portatil.ps1", StringComparison.Ordinal);
        Assert.True(compress >= 0, "O ZIP portátil deve ser montado só com o app e o LEIA-ME.");
        Assert.True(conferir > compress, "O índice do ZIP portátil deve ser conferido logo depois de montado.");
        Assert.Contains("-ZipPath tHgOptimization-portatil.zip", wf);
    }

    [Fact]
    public void Leia_me_declara_o_que_fica_indisponivel_sem_o_agente()
    {
        string texto = File.ReadAllText(LeiaMePath());
        Assert.Contains("portátil", texto, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ThgAgent", texto);
        Assert.Contains("NVMe", texto);
        Assert.Contains("RAM", texto);
        Assert.Contains("overlay", texto, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("instalador", texto, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Interface_declara_o_que_fica_indisponivel_sem_o_agente()
    {
        string texto = SettingsViewModel.AgentStatusText(null);
        Assert.Contains("parado", texto);
        Assert.Contains("NVMe", texto);
        Assert.Contains("RAM", texto);
        Assert.Contains("overlay", texto, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validador_aceita_indice_portatil_com_app_e_leia_me()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l035-").FullName;
        try
        {
            string zip = CreateZip(dir,
                ("tHgOptimization.exe", null),
                ("LEIA-ME.txt", File.ReadAllText(LeiaMePath())));

            var (code, output) = RunValidator(zip);
            Assert.True(code == 0, output);
            Assert.Contains("OK", output);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Validador_recusa_agente_no_zip_e_leia_me_sem_declaracao()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l035-").FullName;
        try
        {
            string comAgente = CreateZip(dir,
                ("tHgOptimization.exe", null),
                ("LEIA-ME.txt", "tHg Optimization"),
                ("ThgAgent.exe", null));
            var (codeAgente, outputAgente) = RunValidator(comAgente);
            Assert.NotEqual(0, codeAgente);
            Assert.Contains("ThgAgent", outputAgente);

            string semDeclaracao = CreateZip(dir,
                ("tHgOptimization.exe", null),
                ("LEIA-ME.txt", "tHg Optimization\nVERSÃO PORTÁTIL (ZIP)"));
            var (codeTexto, outputTexto) = RunValidator(semDeclaracao);
            Assert.NotEqual(0, codeTexto);
            Assert.Contains("LEIA-ME", outputTexto);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static string CreateZip(string dir, params (string Name, string? Content)[] entries)
    {
        string path = Path.Combine(dir, $"portatil-{Guid.NewGuid():N}.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = zip.CreateEntry(name);
            if (content is null) continue;
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
        return path;
    }

    private static (int Code, string Output) RunValidator(string zip)
    {
        if (!File.Exists(ScriptPath()))
            throw new FileNotFoundException($"Validador ausente: {ScriptPath()}");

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
        psi.ArgumentList.Add(ScriptPath());
        psi.ArgumentList.Add("-ZipPath");
        psi.ArgumentList.Add(zip);

        using var p = Process.Start(psi)!;
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(30_000));
        return (p.ExitCode, stdout + "\n" + stderr);
    }
}
