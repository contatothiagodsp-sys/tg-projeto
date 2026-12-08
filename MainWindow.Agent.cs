using System.Diagnostics;
using System.IO;
using ThgOptimization.Infrastructure;

namespace ThgOptimization;

public partial class MainWindow
{
    private bool _agentStartAttempted;

    /// <summary>
    /// Inicia o agente leve em segundo plano (<c>ThgAgent.exe</c>) quando presente ao lado do executável principal
    /// (instalação padrão) e confere a comunicação pelo Named Pipe local. Em modo portátil sem o agente, segue normalmente.
    /// </summary>
    private void EnsureAgentRunningAsync()
    {
        if (_agentStartAttempted) return;
        _agentStartAttempted = true;
        string agentExe = Path.Combine(AppContext.BaseDirectory, "ThgAgent.exe");
        if (!File.Exists(agentExe)) return;

        _ = Task.Run(async () =>
        {
            try
            {
                if (await AgentClient.PingAsync().ConfigureAwait(false) is { Ok: true })
                    return;

                using var proc = Process.Start(new ProcessStartInfo(agentExe, $"--parent-pid {Environment.ProcessId}")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = AppContext.BaseDirectory,
                });

                await Task.Delay(120).ConfigureAwait(false);
                var status = await AgentClient.GetStatusAsync().ConfigureAwait(false);
                if (status is { Ok: true, Status: { } st })
                    AppLog.Info("agente", $"ThgAgent ativo (PID {st.Pid}, {st.PrivateMb} MB privados).");
            }
            catch (Exception ex)
            {
                AppLog.Warn("agente", ex);
            }
        });
    }

    private static void ShutdownAgentBestEffort()
    {
        try
        {
            AgentClient.ShutdownAsync(timeoutMs: 250).GetAwaiter().GetResult();
        }
        catch { }
    }
}
