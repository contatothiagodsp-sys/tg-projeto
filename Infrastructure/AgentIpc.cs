using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ThgOptimization.Infrastructure;

public sealed record AgentRequest(string Command);

public sealed record AgentStatusPayload(
    int Pid,
    long WorkingSetMb,
    long PrivateMb,
    long UptimeSeconds,
    long TotalRamMb,
    long AvailRamMb,
    string Version);

public sealed record AgentResponse(
    bool Ok,
    string Message,
    AgentStatusPayload? Status = null,
    long FreedBytes = 0);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentRequest))]
[JsonSerializable(typeof(AgentResponse))]
[JsonSerializable(typeof(AgentStatusPayload))]
internal sealed partial class AgentJsonContext : JsonSerializerContext { }

/// <summary>
/// Canal IPC por Named Pipe com ACL restrita (Administradores, SYSTEM e o usuário atual) para comunicação
/// entre a interface e o agente leve em segundo plano (<c>ThgAgent.exe</c>), compatível com Trimming e NativeAOT.
/// </summary>
public static class AgentIpc
{
    public const string DefaultPipeName = "tHgOptimization.Agent.v1";
    public const string AgentMutexName = @"Local\ThgOptimization.Agent";
    internal const int MaxMessageBytes = 16 * 1024;

    public static PipeSecurity BuildPipeSecurity()
    {
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        try
        {
            if (WindowsIdentity.GetCurrent().User is { } user)
                sec.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        }
        catch { }
        return sec;
    }
}

public sealed class AgentServer
{
    private readonly string _pipeName;
    private readonly Func<AgentRequest, CancellationToken, Task<AgentResponse>> _handler;

    public AgentServer(string pipeName, Func<AgentRequest, CancellationToken, Task<AgentResponse>> handler)
    {
        _pipeName = pipeName;
        _handler = handler;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var security = AgentIpc.BuildPipeSecurity();
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    4096,
                    4096,
                    security);

                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                await HandleConnectionAsync(pipe, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (IOException)
            {
                // Cliente desconectou antes de concluir; abre próxima instância do pipe.
            }
            finally
            {
                if (pipe != null) await pipe.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

        string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(line) || line.Length > AgentIpc.MaxMessageBytes)
        {
            string bad = JsonSerializer.Serialize(new AgentResponse(false, "Requisição inválida."), AgentJsonContext.Default.AgentResponse);
            await writer.WriteLineAsync(bad.AsMemory(), ct).ConfigureAwait(false);
            return;
        }

        AgentResponse resp;
        try
        {
            var req = JsonSerializer.Deserialize(line, AgentJsonContext.Default.AgentRequest);
            resp = req != null
                ? await _handler(req, ct).ConfigureAwait(false)
                : new AgentResponse(false, "Comando ausente.");
        }
        catch (JsonException)
        {
            resp = new AgentResponse(false, "JSON inválido.");
        }

        string respJson = JsonSerializer.Serialize(resp, AgentJsonContext.Default.AgentResponse);
        await writer.WriteLineAsync(respJson.AsMemory(), ct).ConfigureAwait(false);
    }
}

public static class AgentClient
{
    public static async Task<AgentResponse?> SendAsync(
        string command,
        string pipeName = AgentIpc.DefaultPipeName,
        int timeoutMs = 1500,
        CancellationToken ct = default)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(100, timeoutMs));

            await client.ConnectAsync(cts.Token).ConfigureAwait(false);

            string reqJson = JsonSerializer.Serialize(new AgentRequest(command), AgentJsonContext.Default.AgentRequest);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            await writer.WriteLineAsync(reqJson.AsMemory(), cts.Token).ConfigureAwait(false);

            using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            string? line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line) || line.Length > AgentIpc.MaxMessageBytes) return null;

            return JsonSerializer.Deserialize(line, AgentJsonContext.Default.AgentResponse);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    public static Task<AgentResponse?> PingAsync(string pipeName = AgentIpc.DefaultPipeName, CancellationToken ct = default) =>
        SendAsync("ping", pipeName, 800, ct);

    public static Task<AgentResponse?> GetStatusAsync(string pipeName = AgentIpc.DefaultPipeName, CancellationToken ct = default) =>
        SendAsync("status", pipeName, 1500, ct);

    public static Task<AgentResponse?> PurgeStandbyRamAsync(string pipeName = AgentIpc.DefaultPipeName, CancellationToken ct = default) =>
        SendAsync("purge-ram", pipeName, 4000, ct);

    public static Task<AgentResponse?> ShutdownAsync(string pipeName = AgentIpc.DefaultPipeName, int timeoutMs = 300, CancellationToken ct = default) =>
        SendAsync("shutdown", pipeName, timeoutMs, ct);
}
