using System.Diagnostics;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Agent;

internal static class Program
{
    private static readonly DateTime StartedUtc = DateTime.UtcNow;

    public static async Task<int> Main(string[] args)
    {
        using var single = new Mutex(true, AgentIpc.AgentMutexName, out bool first);
        if (!first) return 0;

        string pipeName = AgentIpc.DefaultPipeName;
        int parentPid = 0;
        bool resident = false;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--pipe" && i + 1 < args.Length) pipeName = args[++i];
            else if (args[i] == "--parent-pid" && i + 1 < args.Length && int.TryParse(args[++i], out int pid)) parentPid = pid;
            else if (args[i] == "--resident") resident = true;
        }

        using var cts = new CancellationTokenSource();

        if (!resident && parentPid > 0)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var parent = Process.GetProcessById(parentPid);
                    await parent.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch { }
                cts.Cancel();
            }, cts.Token);
        }

        var v = typeof(Program).Assembly.GetName().Version ?? new Version(1, 0, 0);
        string version = $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";

        var server = new AgentServer(pipeName, (req, _) =>
        {
            string cmd = req.Command.Trim().ToLowerInvariant();
            if (cmd == "ping")
                return Task.FromResult(new AgentResponse(true, "pong"));

            if (cmd == "status")
            {
                using var self = Process.GetCurrentProcess();
                const long Mb = 1024 * 1024;
                var (totalRam, availRam) = AgentMemoryPurge.ReadRamMb();
                var payload = new AgentStatusPayload(
                    self.Id,
                    self.WorkingSet64 / Mb,
                    self.PrivateMemorySize64 / Mb,
                    (long)(DateTime.UtcNow - StartedUtc).TotalSeconds,
                    totalRam,
                    availRam,
                    version);
                return Task.FromResult(new AgentResponse(true, "ok", payload));
            }

            if (cmd == "purge-ram")
            {
                var (ok, freed, msg) = AgentMemoryPurge.PurgeStandbyList();
                return Task.FromResult(new AgentResponse(ok, msg, FreedBytes: freed));
            }

            if (cmd == "shutdown")
            {
                cts.CancelAfter(30);
                return Task.FromResult(new AgentResponse(true, "encerrando"));
            }

            return Task.FromResult(new AgentResponse(false, $"Comando desconhecido: {req.Command}"));
        });

        await server.RunAsync(cts.Token).ConfigureAwait(false);
        return 0;
    }
}
