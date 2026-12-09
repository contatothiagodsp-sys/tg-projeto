using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ThgOptimization.Infrastructure;

public sealed record AgentRequest(
    string Command,
    Dictionary<string, string>? Args = null);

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
    long FreedBytes = 0,
    string? Data = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AgentRequest))]
[JsonSerializable(typeof(AgentResponse))]
[JsonSerializable(typeof(AgentStatusPayload))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class AgentJsonContext : JsonSerializerContext { }

/// <summary>
/// Canal IPC v2 por Named Pipe endurecido (FirstPipeInstance, ACL somente SYSTEM/Admins/usuário atual,
/// limite de 16 KB antes de alocar string e timeout por conexão) entre a UI Avalonia sem elevação
/// e o daemon Rust elevado (<c>ThgAgent.exe</c>).
/// </summary>
public static class AgentIpc
{
    public const string DefaultPipeName = "tHgOptimization.Agent.v2";
    public const string AgentMutexName = @"Local\ThgOptimization.Agent.v2";
    internal const int MaxMessageBytes = 16 * 1024;

    /// <summary>Testes de UI: nada de iniciar, consultar ou comandar o agente real de quem roda os testes.</summary>
    internal static bool OfflineForTests { get; set; }
    internal const int ConnectionTimeoutMs = 3000;

    public static bool IsValidPipeName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 64) return false;
        if (name.Contains("..", StringComparison.Ordinal)) return false;
        foreach (char c in name)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
                return false;
        }
        return true;
    }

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
                sec.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        }
        catch (Exception ex) { AppLog.Debug("agent-ipc", ex); }
        return sec;
    }

    /// <summary>Localiza <c>ThgAgent.exe</c> ao lado do executável atual (ou na build Rust local em desenvolvimento).</summary>
    public static string? FindAgentExe()
    {
        string sideBySide = Path.Combine(AppContext.BaseDirectory, "ThgAgent.exe");
        if (File.Exists(sideBySide)) return sideBySide;
        return null;
    }

    /// <summary>Garante que o agente esteja respondendo no pipe; se não estiver, tenta iniciá-lo.</summary>
    public static async Task<bool> EnsureAgentRunningAsync(
        string pipeName = DefaultPipeName,
        bool elevate = true,
        int? parentPid = null,
        CancellationToken ct = default)
    {
        if (!IsValidPipeName(pipeName) || OfflineForTests) return false;
        if (await AgentClient.PingAsync(pipeName, ct).ConfigureAwait(false) is { Ok: true }) return true;
        string? exe = FindAgentExe();
        if (exe == null) return false;
        try
        {
            VerifiedLaunch.Run(
                exe,
                (_, canonical) =>
                {
                    var theirs = BinaryTrust.Inspect(canonical);
                    if (Environment.ProcessPath is { Length: > 0 } selfPath)
                        BinaryTrust.CheckSameSigner(BinaryTrust.Inspect(selfPath), theirs);
                    else if (theirs.State == SignatureState.Invalid)
                        throw new InvalidDataException($"Assinatura digital inválida em ThgAgent.exe (0x{theirs.Code:X8}).");
                },
                canonicalExe =>
                {
                    var psi = elevate
                        ? new ProcessStartInfo(canonicalExe)
                        {
                            UseShellExecute = true,
                            Verb = "runas",
                            CreateNoWindow = true,
                        }
                        : new ProcessStartInfo(canonicalExe)
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            WorkingDirectory = Path.GetDirectoryName(canonicalExe) ?? AppContext.BaseDirectory,
                        };
                    if (pipeName != DefaultPipeName)
                    {
                        psi.ArgumentList.Add("--pipe");
                        psi.ArgumentList.Add(pipeName);
                    }
                    if (parentPid is > 4)
                    {
                        psi.ArgumentList.Add("--parent-pid");
                        psi.ArgumentList.Add(parentPid.Value.ToString(CultureInfo.InvariantCulture));
                    }
                    using var _ = Process.Start(psi);
                    return true;
                },
                deleteRefused: false);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            AppLog.Warn("agent-ipc", ex);
            return false;
        }
        for (int i = 0; i < 15; i++)
        {
            await Task.Delay(150, ct).ConfigureAwait(false);
            if (await AgentClient.PingAsync(pipeName, ct).ConfigureAwait(false) is { Ok: true }) return true;
        }
        return false;
    }
}

public sealed class AgentServer
{
    private readonly string _pipeName;
    private readonly Func<AgentRequest, CancellationToken, Task<AgentResponse>> _handler;

    public AgentServer(string pipeName, Func<AgentRequest, CancellationToken, Task<AgentResponse>> handler)
    {
        if (!AgentIpc.IsValidPipeName(pipeName))
            throw new ArgumentException("Nome de pipe inválido.", nameof(pipeName));
        _pipeName = pipeName;
        _handler = handler;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var security = AgentIpc.BuildPipeSecurity();
        await using var pipe = NamedPipeServerStreamAcl.Create(
            _pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            AgentIpc.MaxMessageBytes,
            AgentIpc.MaxMessageBytes,
            security);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                await HandleConnectionAsync(pipe, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (IOException)
            {
                // Cliente desconectou antes de concluir; reutiliza a instância única do pipe.
            }
            finally
            {
                if (pipe.IsConnected)
                {
                    try
                    {
                        await Task.Run(() => { try { pipe.WaitForPipeDrain(); } catch { } })
                            .WaitAsync(TimeSpan.FromMilliseconds(500))
                            .ConfigureAwait(false);
                    }
                    catch { }
                    try { pipe.Disconnect(); } catch { }
                }
            }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connCts.CancelAfter(AgentIpc.ConnectionTimeoutMs);

        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        string? line = await ReadBoundedLineAsync(pipe, AgentIpc.MaxMessageBytes, connCts.Token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(line))
        {
            string bad = JsonSerializer.Serialize(new AgentResponse(false, "Requisição inválida ou acima de 16 KB."), AgentJsonContext.Default.AgentResponse);
            await writer.WriteLineAsync(bad.AsMemory(), connCts.Token).ConfigureAwait(false);
            return;
        }

        AgentResponse resp;
        try
        {
            var req = JsonSerializer.Deserialize(line, AgentJsonContext.Default.AgentRequest);
            resp = req != null
                ? await _handler(req, connCts.Token).ConfigureAwait(false)
                : new AgentResponse(false, "Comando ausente.");
        }
        catch (JsonException)
        {
            resp = new AgentResponse(false, "JSON inválido.");
        }

        string respJson = JsonSerializer.Serialize(resp, AgentJsonContext.Default.AgentResponse);
        await writer.WriteLineAsync(respJson.AsMemory(), connCts.Token).ConfigureAwait(false);
    }

    /// <summary>Lê até a primeira quebra de linha respeitando maxBytes ANTES de alocar string.</summary>
    internal static async Task<string?> ReadBoundedLineAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        byte[] buf = new byte[maxBytes + 1];
        int total = 0;
        while (total < buf.Length)
        {
            int n = await stream.ReadAsync(buf.AsMemory(total, buf.Length - total), ct).ConfigureAwait(false);
            if (n == 0) break;
            int end = total + n;
            int nl = Array.IndexOf(buf, (byte)'\n', total, n);
            if (nl >= 0)
            {
                if (nl > maxBytes) return null;
                int trimCr = nl > 0 && buf[nl - 1] == '\r' ? nl - 1 : nl;
                return Encoding.UTF8.GetString(buf, 0, trimCr);
            }
            total = end;
            if (total > maxBytes) return null;
        }
        return total > 0 && total <= maxBytes ? Encoding.UTF8.GetString(buf, 0, total).TrimEnd('\r', '\n') : null;
    }
}

public static class AgentClient
{
    public static Task<AgentResponse?> SendAsync(
        string command,
        string pipeName = AgentIpc.DefaultPipeName,
        int timeoutMs = 1500,
        CancellationToken ct = default) =>
        SendAsync(command, args: null, pipeName, timeoutMs, ct);

    public static async Task<AgentResponse?> SendAsync(
        string command,
        Dictionary<string, string>? args,
        string pipeName = AgentIpc.DefaultPipeName,
        int timeoutMs = 1500,
        CancellationToken ct = default)
    {
        if (!AgentIpc.IsValidPipeName(pipeName) || AgentIpc.OfflineForTests) return null;
        try
        {
            // Identification: o servidor pode saber quem é o cliente, mas não agir em nome dele (sem personificação).
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(100, timeoutMs));

            await client.ConnectAsync(cts.Token).ConfigureAwait(false);
            if (pipeName == AgentIpc.DefaultPipeName && !IsTrustedAgentServer(client))
            {
                AppLog.Warn("agent-ipc", "O pipe do agente está em mãos de outro processo; requisição não enviada.");
                return null;
            }

            string reqJson = JsonSerializer.Serialize(new AgentRequest(command, args), AgentJsonContext.Default.AgentRequest);
            byte[] payload = Encoding.UTF8.GetBytes(reqJson + "\n");
            if (payload.Length > AgentIpc.MaxMessageBytes) return null;
            await client.WriteAsync(payload, cts.Token).ConfigureAwait(false);
            await client.FlushAsync(cts.Token).ConfigureAwait(false);

            string? line = await AgentServer.ReadBoundedLineAsync(client, AgentIpc.MaxMessageBytes, cts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line)) return null;

            return JsonSerializer.Deserialize(line, AgentJsonContext.Default.AgentResponse);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Quem está do outro lado do pipe padrão é mesmo o agente? Outro processo do usuário pode criar o pipe antes (posseiro) e
    /// receber e forjar tudo. Vale quando:
    /// - o dono do pipe é Administradores ou SYSTEM (o agente elevado da tarefa agendada); um processo comum não consegue pôr
    ///   esse dono, mesmo controlando a própria ACL; ou
    /// - o processo servidor é o ThgAgent.exe da pasta do app (o agente sem elevação que a própria UI inicia).
    /// </summary>
    internal static bool IsTrustedAgentServer(NamedPipeClientStream client)
    {
        try
        {
            var owner = client.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner != null && (owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || owner.IsWellKnown(WellKnownSidType.LocalSystemSid)))
                return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException) { AppLog.Debug("agent-ipc", ex); }

        if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out uint pid) || pid == 0) return false;
        return IsExpectedAgentImage(ProcessUtil.ImagePath((int)pid));
    }

    internal static bool IsExpectedAgentImage(string? image)
    {
        if (string.IsNullOrEmpty(image)) return false;
        string expected = Path.Combine(AppContext.BaseDirectory, "ThgAgent.exe");
        try { return string.Equals(Path.GetFullPath(image), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint serverProcessId);

    public static bool IsPipePresent(string pipeName = AgentIpc.DefaultPipeName)
    {
        if (AgentIpc.OfflineForTests) return false;
        try
        {
            return Directory.EnumerateFiles(@"\\.\pipe\", pipeName).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    public static Task<AgentResponse?> PingAsync(string pipeName = AgentIpc.DefaultPipeName, CancellationToken ct = default) =>
        SendAsync("ping", pipeName, 800, ct);

    public static Task<AgentResponse?> GetStatusAsync(string pipeName = AgentIpc.DefaultPipeName, CancellationToken ct = default) =>
        SendAsync("status", pipeName, 1500, ct);

    public static Task<AgentResponse?> PurgeStandbyRamAsync(string pipeName = AgentIpc.DefaultPipeName, CancellationToken ct = default) =>
        SendAsync("purge-ram", pipeName, 4000, ct);

    public static Task<AgentResponse?> SetOverlayVisibleAsync(bool visible, string pipeName = AgentIpc.DefaultPipeName, int timeoutMs = 600, CancellationToken ct = default) =>
        SendAsync(visible ? "overlay-show" : "overlay-hide", pipeName, timeoutMs, ct);

    public static Task<AgentResponse?> UpdateOverlayMetricsAsync(
        double fps,
        double low1,
        double frametimeMs,
        float? gpuTempC,
        float? cpuTempC,
        string? gameName,
        string pipeName = AgentIpc.DefaultPipeName,
        int timeoutMs = 400,
        CancellationToken ct = default)
    {
        var args = new Dictionary<string, string>(6)
        {
            ["fps"] = fps.ToString("0.##", CultureInfo.InvariantCulture),
            ["low1"] = low1.ToString("0.##", CultureInfo.InvariantCulture),
            ["frametime"] = frametimeMs.ToString("0.##", CultureInfo.InvariantCulture),
        };
        // Vazio = "sem valor agora": o agente apaga a temperatura ou o jogo antigo em vez de mantê-los na tela.
        args["gpuTemp"] = gpuTempC is float gt ? gt.ToString("0.#", CultureInfo.InvariantCulture) : "";
        args["cpuTemp"] = cpuTempC is float ctVal ? ctVal.ToString("0.#", CultureInfo.InvariantCulture) : "";
        args["game"] = string.IsNullOrWhiteSpace(gameName) ? "" : gameName;
        return SendAsync("overlay-update", args, pipeName, timeoutMs, ct);
    }

    public static Task<AgentResponse?> SetGameBoostAsync(bool active, string pipeName = AgentIpc.DefaultPipeName, int timeoutMs = 800, CancellationToken ct = default) =>
        SendAsync(active ? "game-boost-start" : "game-boost-stop", pipeName, timeoutMs, ct);

    public static Task<AgentResponse?> ApplyTweakAsync(string id, string pipeName = AgentIpc.DefaultPipeName, int timeoutMs = 2500, CancellationToken ct = default) =>
        SendAsync("apply-tweak", new Dictionary<string, string>(1) { ["id"] = id }, pipeName, timeoutMs, ct);

    public static Task<AgentResponse?> ReadNvmeHealthAsync(string pipeName = AgentIpc.DefaultPipeName, int timeoutMs = 1200, CancellationToken ct = default) =>
        SendAsync("nvme-health", pipeName, timeoutMs, ct);

    public static Task<AgentResponse?> ShutdownAsync(string pipeName = AgentIpc.DefaultPipeName, int timeoutMs = 300, CancellationToken ct = default) =>
        SendAsync("shutdown", pipeName, timeoutMs, ct);
}
