using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

public sealed class Milestone5AgentIpcTests
{
    [Fact]
    public async Task AgentServer_rejects_request_exceeding_16KB_without_string_allocation()
    {
        string pipe = "thg-m5-cap-" + Guid.NewGuid().ToString("N");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = new AgentServer(pipe, (_, _) => Task.FromResult(new AgentResponse(true, "unexpected")));
        var run = server.RunAsync(cts.Token);

        using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(cts.Token);

        byte[] huge = new byte[AgentIpc.MaxMessageBytes + 128];
        Array.Fill(huge, (byte)'x');
        huge[^1] = (byte)'\n';
        await client.WriteAsync(huge, cts.Token);
        await client.FlushAsync(cts.Token);

        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
        string? reply = await reader.ReadLineAsync(cts.Token);
        Assert.NotNull(reply);
        Assert.Contains("16 KB", reply!);

        cts.Cancel();
        await run;
    }

    internal sealed class LiveAgentFactAttribute : FactAttribute
    {
        public LiveAgentFactAttribute()
        {
            bool inCi = string.Equals(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true", StringComparison.OrdinalIgnoreCase);
            if (inCi || Environment.GetEnvironmentVariable("THG_AGENT_TESTS") == "1") return;

            string? root = FindRepoRoot();
            string? exe = null;
            if (root != null)
            {
                string candidate = Path.Combine(root, "agent-rs", "target", "release", "ThgAgent.exe");
                if (File.Exists(candidate)) exe = candidate;
            }
            if (exe == null)
            {
                string sideBySide = Path.Combine(AppContext.BaseDirectory, "ThgAgent.exe");
                if (File.Exists(sideBySide)) exe = sideBySide;
            }
            if (exe == null)
            {
                Skip = "ThgAgent.exe (release) não encontrado para teste ao vivo do agente.";
                return;
            }
            if (root != null)
            {
                string cargoToml = Path.Combine(root, "agent-rs", "Cargo.toml");
                if (File.Exists(cargoToml) && File.GetLastWriteTimeUtc(exe) < File.GetLastWriteTimeUtc(cargoToml))
                    Skip = "ThgAgent.exe (release) desatualizado em relação a agent-rs/Cargo.toml (recompile o agente ou rode no CI).";
            }
        }
    }

    [LiveAgentFact]
    public async Task AgentIpc_live_rust_daemon_responds_to_ping_status_nvme_and_shutdown()
    {
        string? root = FindRepoRoot();
        Assert.NotNull(root);
        string exe = Path.Combine(root!, "agent-rs", "target", "release", "ThgAgent.exe");
        if (!File.Exists(exe))
            exe = Path.Combine(AppContext.BaseDirectory, "ThgAgent.exe");
        Assert.True(File.Exists(exe), $"ThgAgent.exe (release) não encontrado: {exe}");

        string pipe = "thg-m5-rs-" + Guid.NewGuid().ToString("N");
        using var proc = Process.Start(new ProcessStartInfo(exe, $"--pipe {pipe} --no-overlay --no-watch")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        Assert.NotNull(proc);

        try
        {
            AgentResponse? ping = null;
            for (int i = 0; i < 20; i++)
            {
                ping = await AgentClient.PingAsync(pipe);
                if (ping?.Ok == true) break;
                await Task.Delay(100);
            }
            Assert.NotNull(ping);
            Assert.True(ping!.Ok);
            Assert.Equal("pong", ping.Message);

            Assert.True(AgentClient.IsPipePresent(pipe));
            Assert.False(AgentClient.IsPipePresent("thg-nonexistent-" + Guid.NewGuid().ToString("N")));

            var status = await AgentClient.GetStatusAsync(pipe);
            Assert.NotNull(status);
            Assert.True(status!.Ok);
            Assert.Equal(AppUpdater.Current.ToString(3), status.Status?.Version);

            // Com --no-overlay não há renderizador: o agente recusa em vez de dizer "ok" e a UI fica com o overlay dela (3.1).
            var showOv = await AgentClient.SetOverlayVisibleAsync(true, pipe);
            Assert.NotNull(showOv);
            Assert.False(showOv!.Ok);

            var updOv = await AgentClient.UpdateOverlayMetricsAsync(144.5, 118.2, 6.9, 62f, 58f, "cs2", pipe);
            Assert.NotNull(updOv);
            Assert.True(updOv!.Ok);

            var hideOv = await AgentClient.SetOverlayVisibleAsync(false, pipe);
            Assert.NotNull(hideOv);
            Assert.True(hideOv!.Ok);

            var boostOn = await AgentClient.SetGameBoostAsync(true, pipe);
            Assert.NotNull(boostOn);
            Assert.True(boostOn!.Ok);

            var boostOff = await AgentClient.SetGameBoostAsync(false, pipe);
            Assert.NotNull(boostOff);
            Assert.True(boostOff!.Ok);

            var nvme = await AgentClient.ReadNvmeHealthAsync(pipe);
            Assert.NotNull(nvme);
            Assert.True(nvme!.Ok);
            Assert.False(string.IsNullOrWhiteSpace(nvme.Data));

            var disallowed = await AgentClient.SendAsync("apply-tweak", new Dictionary<string, string> { ["id"] = "arbitrary_cmd" }, pipe, 2500);
            Assert.NotNull(disallowed);
            Assert.False(disallowed!.Ok);

            var shutdown = await AgentClient.ShutdownAsync(pipe, 1500);
            Assert.NotNull(shutdown);
            Assert.True(shutdown!.Ok);

            Assert.True(proc!.WaitForExit(5000));
        }
        finally
        {
            try { if (!proc!.HasExited) proc.Kill(true); } catch { }
        }
    }

    [Fact]
    public void DiskHealth_ParseAgentNvmeJson_decodes_rust_daemon_payload()
    {
        const string json = """
            [
              {
                "driveIndex": 0,
                "criticalWarning": 0,
                "tempC": 43.5,
                "availableSparePct": 100,
                "percentageUsed": 4,
                "readGb": 12450.25,
                "writtenGb": 8910.5,
                "powerOnHours": 1420,
                "unsafeShutdowns": 7,
                "mediaErrors": 0
              }
            ]
            """;

        var parsed = DiskHealth.ParseAgentNvmeJson(json);
        Assert.True(parsed.TryGetValue(0, out var log));
        Assert.Equal(43.5, log!.CompositeTempC);
        Assert.Equal((byte)100, log.AvailableSpare);
        Assert.Equal((byte)4, log.PercentageUsed);
        Assert.Equal(1420, log.PowerOnHours);
        Assert.Equal(12450.25, log.ReadGb);
        Assert.Equal(8910.5, log.WrittenGb);
        Assert.Equal(7, log.UnsafeShutdowns);
        Assert.Equal(0, log.MediaErrors);
    }

    private static string? FindRepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "tHgOptimization.sln"))) return d.FullName;
        return null;
    }
}
