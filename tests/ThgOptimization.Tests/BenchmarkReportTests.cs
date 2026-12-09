using System.IO;
using ThgOptimization.Core.Benchmark;

namespace ThgOptimization.Tests;

public class BenchmarkReportTests
{
    private static AbComparison Result(string labelA = "Padrão", string labelB = "XMP")
    {
        var a = new BenchmarkSession("CS2", labelA, new DateTime(2026, 11, 3, 20, 15, 30), 120, 90, 75, 11.1, 0.2, 8.3, 6000, 1, null) { P95Ms = 9.5, P999Ms = 15.0 };
        var b = new BenchmarkSession("CS2", labelB, new DateTime(2026, 11, 3, 20, 20, 30), 145, 112, 95, 8.9, 0.1, 6.8, 7200, 0, null) { P95Ms = 7.8, P999Ms = 11.5 };
        return FrameTimeStatistics.Compare(new[] { a, a, a }, new[] { b, b, b }, aIsBaseline: true) with
        {
            ComparedAt = new DateTime(2026, 11, 3, 20, 15, 30),
        };
    }

    [Fact]
    public void Html_has_every_metric_the_verdict_and_the_colors()
    {
        string html = BenchmarkReport.BuildHtml(Result(), null);
        string shown = System.Net.WebUtility.HtmlDecode(html); // o que o navegador mostra
        foreach (string text in new[] { "FPS médio", "1% low", "0,1% low", "Engasgos", "P99", "P99,9", "t de Student", "d de Cohen", "Melhora significativa (p < 0.05" })
            Assert.Contains(text, shown);
        Assert.Contains("class=\"good\">+", html);
        Assert.DoesNotContain("<img", html);
    }

    [Fact]
    public void Chart_is_embedded_so_the_file_works_alone()
    {
        string html = BenchmarkReport.BuildHtml(Result(), new byte[] { 1, 2, 3 });
        Assert.Contains("src=\"data:image/png;base64,AQID\"", html);
        Assert.DoesNotContain("http://", html);
        Assert.DoesNotContain("https://", html);
    }

    [Fact]
    public void Labels_cannot_inject_html()
    {
        string html = BenchmarkReport.BuildHtml(Result("<script>alert(1)</script>", "b&b"), null);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("b&amp;b", html);
    }

    [Fact]
    public void Labels_cannot_leave_the_report_folder()
    {
        string name = BenchmarkReport.FileName(Result(@"..\..\Windows", "a/b:c?"));
        Assert.Equal(name, Path.GetFileName(name));
        Assert.StartsWith("20261103-201530-", name);
        Assert.EndsWith(".html", name);
    }

    [Fact]
    public void Report_is_saved_in_the_given_folder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "thg-lab-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = BenchmarkReport.Save(Result(), null, folder);
            Assert.Equal(folder, Path.GetDirectoryName(path));
            Assert.Contains("Performance Lab", File.ReadAllText(path));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void Default_folder_is_in_documents()
    {
        Assert.EndsWith(Path.Combine("tHgOptimization", "BenchLab"), BenchmarkReport.Folder);
    }
}
