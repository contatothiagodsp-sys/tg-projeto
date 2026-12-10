namespace ThgOptimization.Tests;

/// <summary>Travas da Fase 0 que moram fora do código C#: CI de segurança e aprovação antes de publicar a versão estável.</summary>
public class Fase0Tests
{
    private static string Repo(params string[] path) => File.ReadAllText(Path.Combine(new[] { RepoText.Root }.Concat(path).ToArray()));

    [Fact]
    public void Release_estavel_espera_aprovacao_no_ambiente_release()
    {
        string wf = Repo(".github", "workflows", "publicar.yml");
        Assert.Contains("environment: release", wf);
        Assert.Contains("needs: [versao, aprovacao]", wf);
        Assert.Contains("needs.aprovacao.result == 'skipped'", wf);
    }

    [Fact]
    public void Ci_de_seguranca_confere_dependencias_e_codigo()
    {
        string wf = Repo(".github", "workflows", "seguranca.yml");
        Assert.Contains("--vulnerable --include-transitive", wf);
        Assert.Contains("cargo deny", wf);
        Assert.Contains("github/codeql-action/analyze@", wf);
        Assert.Contains("package-ecosystem: cargo", Repo(".github", "dependabot.yml"));
        Assert.Contains("unknown-git = \"deny\"", Repo("agent-rs", "deny.toml"));
    }

    [Fact]
    public void Actions_de_terceiros_fixadas_por_sha()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoText.Root, ".github", "workflows"), "*.yml"))
            foreach (var line in File.ReadAllLines(file).Where(l => l.TrimStart().StartsWith("- uses:") || l.TrimStart().StartsWith("uses:")))
                Assert.Matches(@"@[0-9a-f]{40}\b", line);
    }
}
