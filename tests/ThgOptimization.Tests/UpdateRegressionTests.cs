using ThgOptimization;
using ThgOptimization.Core.Intelligence;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Aviso de piora depois de atualizar driver ou Windows (voltou na 3.2; os casos são os da 2.4).</summary>
public class UpdateRegressionTests
{
    private static GameSessionRecord Session(int daysAgo, double low1, double avg, string driver, string os = "26300.1") =>
        new(new DateTime(2026, 12, 8).AddDays(-daysAgo), "Cyberpunk 2077", 30, avg, low1, false, Driver: driver, Os: os);

    [Fact]
    public void Warns_once_after_two_sessions_on_the_new_driver()
    {
        var old1 = Session(10, 80, 120, "32.0.15.6000");
        var old2 = Session(8, 82, 121, "32.0.15.6000");
        var new1 = Session(2, 60, 110, "32.0.15.7000");
        var new2 = Session(1, 62, 111, "32.0.15.7000");

        Assert.Null(UpdateRegression.Check(new[] { new1, old2, old1 }, new1));

        var f = UpdateRegression.Check(new[] { new2, new1, old2, old1 }, new2)!;
        Assert.True(f.Worse);
        Assert.Contains("32.0.15.6000 → 32.0.15.7000", f.Text);
        Assert.True(f.Low1Change < -0.2);

        var new3 = Session(0, 61, 110, "32.0.15.7000");
        Assert.Null(UpdateRegression.Check(new[] { new3, new2, new1, old2, old1 }, new3));
    }

    [Fact]
    public void Ignores_noise_and_credits_improvements()
    {
        var old1 = Session(10, 80, 120, "A");
        var old2 = Session(8, 82, 121, "A");
        var noisy = new[] { Session(1, 79, 119, "B"), Session(2, 78, 120, "B"), old2, old1 };
        Assert.Null(UpdateRegression.Check(noisy, noisy[0]));

        var better = new[] { Session(1, 95, 125, "B"), Session(2, 94, 124, "B"), old2, old1 };
        var f = UpdateRegression.Check(better, better[0])!;
        Assert.False(f.Worse);
        Assert.Contains("melhorou", f.Title);
    }

    [Fact]
    public void Names_the_windows_build_when_the_driver_did_not_change()
    {
        var list = new[]
        {
            Session(1, 60, 100, "A", "26300.2"), Session(2, 61, 100, "A", "26300.2"),
            Session(8, 80, 120, "A", "26300.1"), Session(10, 81, 121, "A", "26300.1"),
        };
        var f = UpdateRegression.Check(list, list[0])!;
        Assert.Contains("Windows build 26300.1 → 26300.2", f.Text);
    }

    [Fact]
    public void Sessions_without_fingerprint_never_warn()
    {
        var list = new[]
        {
            new GameSessionRecord(DateTime.Now, "X", 30, 60, 40, false),
            new GameSessionRecord(DateTime.Now.AddDays(-1), "X", 30, 120, 80, false),
        };
        Assert.Null(UpdateRegression.Check(list, list[0]));
    }
}
