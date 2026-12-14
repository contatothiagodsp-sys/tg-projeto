using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>A versão é um número só: o do .csproj, igual em todos os lugares.</summary>
public class VersionDisplayTests
{
    private static string Repo(params string[] path)
    {
        string dir = RepoText.Root;
        return File.ReadAllText(Path.Combine(new[] { dir }.Concat(path).ToArray()));
    }

    private static string ProjectVersion() =>
        XDocument.Parse(Repo("Directory.Build.props")).Descendants("Version").Single().Value;

    /// <summary>O regex das versões até a 1.7.37, que já estão instaladas e não mudam mais: primeiro número do título.</summary>
    private static Version LegacyParse(string title) => new(Regex.Match(title, @"\d+\.\d+\.\d+").Value);

    [Fact]
    public void Project_version_has_three_numbers()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+$", ProjectVersion());
    }

    [Fact]
    public void Running_version_is_the_project_version()
    {
        Assert.Equal(ProjectVersion(), AppUpdater.Current.ToString());
    }

    [Fact]
    public void Each_version_has_its_changelog_section()
    {
        Assert.Contains($"## [{ProjectVersion()}]", Repo("CHANGELOG.md"));
    }

    [Fact]
    public void Update_messages_name_the_real_version()
    {
        var next = new Version(1, 7, 5);
        Assert.Equal("Atualizar para a versão 1.7.5", AppUpdater.ActionLabel(next));
        Assert.Equal("Atualização 1.7.5 disponível", AppUpdater.AvailableLabel(next));
        Assert.Equal("A versão 1.7.5 está disponível.", AppUpdater.AvailableMessage(next));
    }

    [Fact]
    public void Exe_properties_do_not_carry_the_commit_hash()
    {
        string version = typeof(AppUpdater).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
        Assert.Equal(ProjectVersion(), version);
    }

    [Theory]
    [InlineData("tHg Optimization 1.7.4", "1.7.4")]
    [InlineData("compat 1.7.9999 - tHg Optimization 1.7.4", "1.7.4")]
    [InlineData("tHg Optimization 1.7.38", "1.7.38")]
    public void New_apps_read_the_real_version_from_the_title(string title, string expected)
    {
        Assert.Equal(new Version(expected), AppUpdater.ParseVersion("latest", title));
    }

    /// <summary>Sem o número de transição, quem está na 1.7.37 nunca receberia a 1.7.4, porque 1.7.4 é menor que 1.7.37.</summary>
    [Fact]
    public void Installed_counter_builds_get_the_update_through_the_transition_number()
    {
        var newest = new Version(1, 7, 37);
        Assert.True(new Version(1, 7, 4) < newest);
        Assert.True(LegacyParse("compat 1.7.9999 - tHg Optimization 1.7.4") > newest);
    }

    [Fact]
    public void Updated_app_is_not_offered_its_own_version_again()
    {
        var parsed = AppUpdater.ParseVersion("latest", "compat 1.7.9999 - tHg Optimization 1.7.4");
        Assert.False(parsed > new Version(1, 7, 4));
    }

    [Fact]
    public void Workflow_has_no_second_version_number()
    {
        string workflow = Repo(".github", "workflows", "publicar.yml");
        Assert.DoesNotContain("GITHUB_RUN_NUMBER", workflow);
        Assert.DoesNotContain("(build", workflow);
        Assert.Contains("$titulo = \"tHg Optimization $env:APPVER\"", workflow);
        Assert.Contains("-le [version]'1.7.37') { $titulo = \"compat 1.7.9999 - $titulo\" }", workflow);
        Assert.Contains("--title $titulo", workflow);
    }

    [Fact]
    public void Workflow_does_not_publish_the_same_version_twice()
    {
        string workflow = Repo(".github", "workflows", "publicar.yml");
        Assert.Contains("$atual.EndsWith(\"tHg Optimization $ver\")", workflow);
        Assert.Contains("env.PUBLICAR == 'true' && startsWith(github.ref, 'refs/heads/')", workflow);
    }

    [Fact]
    public void Installer_shows_the_full_version()
    {
        string installer = Repo("installer", "tHgOptimization.iss");
        Assert.DoesNotContain("ShortVersion", installer);
        Assert.Contains("AppVersion={#AppVersion}", installer);
    }

    [Fact]
    public void Agent_cargo_version_matches_directory_build_props()
    {
        string cargo = Repo("agent-rs", "Cargo.toml");
        var m = Regex.Match(cargo, @"^version\s*=\s*""([^""]+)""", RegexOptions.Multiline);
        Assert.True(m.Success);
        Assert.Equal(ProjectVersion(), m.Groups[1].Value);
    }

    [Fact]
    public void Workflows_verify_agent_version_during_preparation()
    {
        string build = Repo(".github", "workflows", "build.yml");
        string publicar = Repo(".github", "workflows", "publicar.yml");
        foreach (string wf in new[] { build, publicar })
        {
            Assert.Contains(".github/scripts/check-agent-version.ps1", wf);
            Assert.Contains("-RequireBinary", wf);
        }
    }

    [Fact]
    public void Check_agent_version_script_fails_on_divergent_fixture_and_passes_when_aligned()
    {
        string dir = Directory.CreateTempSubdirectory("thg-l047-").FullName;
        try
        {
            string script = Path.Combine(RepoText.Root, ".github", "scripts", "check-agent-version.ps1");
            string props = Path.Combine(dir, "Directory.Build.props");
            string cargo = Path.Combine(dir, "Cargo.toml");
            string exe = Path.Combine(dir, "ThgAgent.exe");

            File.WriteAllText(props, "<Project><PropertyGroup><Version>3.2.1</Version></PropertyGroup></Project>");
            File.WriteAllText(cargo, "[package]\nname = \"ThgAgent\"\nversion = \"3.2.0\"\n");

            var (codeDiff, outDiff) = RunCheckScript(script, props, cargo, exe, requireBinary: false);
            Assert.NotEqual(0, codeDiff);
            Assert.Contains("divergente do ThgAgent", outDiff);

            File.WriteAllText(cargo, "[package]\nname = \"ThgAgent\"\nversion = \"3.2.1\"\n");
            var (codeMissingBin, outMissingBin) = RunCheckScript(script, props, cargo, exe, requireBinary: true);
            Assert.NotEqual(0, codeMissingBin);
            Assert.Contains("ThgAgent.exe", outMissingBin);
            Assert.Contains("encontrado", outMissingBin);

            File.WriteAllBytes(exe, new byte[] { (byte)'M', (byte)'Z' });
            File.SetLastWriteTimeUtc(exe, File.GetLastWriteTimeUtc(cargo).AddSeconds(2));
            var (codeOk, outOk) = RunCheckScript(script, props, cargo, exe, requireBinary: true);
            Assert.Equal(0, codeOk);
            Assert.Contains("OK:", outOk);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static (int Code, string Output) RunCheckScript(string script, string props, string cargo, string exe, bool requireBinary)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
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
        psi.ArgumentList.Add(script);
        psi.ArgumentList.Add("-PropsPath");
        psi.ArgumentList.Add(props);
        psi.ArgumentList.Add("-CargoTomlPath");
        psi.ArgumentList.Add(cargo);
        psi.ArgumentList.Add("-AgentExePath");
        psi.ArgumentList.Add(exe);
        if (requireBinary) psi.ArgumentList.Add("-RequireBinary");

        using var p = System.Diagnostics.Process.Start(psi)!;
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(15_000));
        return (p.ExitCode, stdout + "\n" + stderr);
    }
}
