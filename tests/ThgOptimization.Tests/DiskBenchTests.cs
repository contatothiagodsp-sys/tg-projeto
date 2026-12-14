using System.Diagnostics;
using System.IO;
using ThgOptimization.Infrastructure;
using Xunit;

namespace ThgOptimization.Tests;

public class DiskBenchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thg-diskbench-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Pasta_com_juncao_e_recusada_sem_criar_bench_tmp_no_alvo()
    {
        string target = Path.Combine(_root, "protegida");
        string junction = Path.Combine(_root, "tHgOptimizationBench");
        Directory.CreateDirectory(target);

        using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        proc.WaitForExit(5000);
        Assert.Equal(0, proc.ExitCode);

        var ex = Assert.Throws<UnauthorizedAccessException>(() =>
            DiskBench.OpenVerifiedBenchFile(junction, "bench.tmp", 4096, FileOptions.WriteThrough));
        Assert.Contains("reparse point", ex.Message);
        Assert.False(File.Exists(Path.Combine(target, "bench.tmp")));
    }

    [Fact]
    public void Pasta_comum_abre_bench_tmp_e_confere_caminho_final_pelo_handle()
    {
        string dir = Path.Combine(_root, "tHgOptimizationBench");
        var (dirLock, handle, expectedFinal) = DiskBench.OpenVerifiedBenchFile(dir, "bench.tmp", 4096, FileOptions.WriteThrough);
        using (dirLock)
        using (handle)
        {
            Assert.True(DiskBench.VerifyHandleMatchesExpectedPath(handle, expectedFinal));
            Assert.Equal(expectedFinal, SafeDelete.FinalPath(handle), ignoreCase: true);
            Assert.False(DiskBench.VerifyHandleMatchesExpectedPath(handle, expectedFinal + ".outro"));
        }
    }
}
