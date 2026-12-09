using ThgOptimization;
using Xunit;

namespace ThgOptimization.Tests;

public class UpdateChannelTests
{
    private static string Release(string tag, string name, bool prerelease, string sha = "sha256:" + "ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12ab12") => $$"""
        {
          "tag_name": "{{tag}}", "name": "{{name}}", "prerelease": {{(prerelease ? "true" : "false")}}, "body": "notas",
          "assets": [
            { "name": "tHgOptimization.exe", "browser_download_url": "https://github.com/o/r/releases/download/{{tag}}/tHgOptimization.exe", "size": 10, "digest": "{{sha}}" },
            { "name": "tHgOptimization-Setup-3.2.0.exe", "browser_download_url": "https://github.com/o/r/releases/download/{{tag}}/tHgOptimization-Setup-3.2.0.exe", "size": 100, "digest": "{{sha}}", "url": "https://api.github.com/repos/o/r/releases/assets/1" }
          ]
        }
        """;

    private static UpdateInfo Info(string v) => new(Version.Parse(v), "https://github.com/x", new string('a', 64), 1, "");

    [Fact]
    public void Beta_release_version_comes_from_title()
    {
        var u = AppUpdater.Parse(Release("beta", "tHg Optimization 3.2.0 beta", prerelease: true), requirePrerelease: true);
        Assert.NotNull(u);
        Assert.Equal(new Version(3, 2, 0), u!.Version);
        Assert.Contains("Setup-3.2.0", u.Url);
    }

    [Fact]
    public void Beta_channel_refuses_a_tag_that_is_not_prerelease()
    {
        // Alguém recria "beta" como release normal: o canal beta não trata isso como versão de teste.
        Assert.Null(AppUpdater.Parse(Release("beta", "tHg Optimization 3.2.0 beta", prerelease: false), requirePrerelease: true));
    }

    [Fact]
    public void Release_without_sha_is_refused()
    {
        Assert.Null(AppUpdater.Parse(Release("latest", "tHg Optimization 3.2.0", prerelease: false, sha: "")));
    }

    [Fact]
    public void Pick_prefers_the_highest_version_above_current()
    {
        var cur = new Version(3, 1, 2);
        Assert.Equal(new Version(3, 2, 0), AppUpdater.Pick(Info("3.1.2"), Info("3.2.0"), cur)!.Version);
        // A estável passou a beta: quem está na beta volta para a estável.
        Assert.Equal(new Version(3, 3, 0), AppUpdater.Pick(Info("3.3.0"), Info("3.2.0"), cur)!.Version);
        Assert.Null(AppUpdater.Pick(Info("3.1.2"), Info("3.1.0"), cur));
        Assert.Null(AppUpdater.Pick(null, null, cur));
        Assert.Equal(new Version(3, 2, 0), AppUpdater.Pick(null, Info("3.2.0"), cur)!.Version);
    }
}
