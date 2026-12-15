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
    string Version,
    bool Elevated = false,
    string[]? Capabilities = null)
{
    public bool Supports(string capability) =>
        Capabilities is { Length: > 0 } && Array.IndexOf(Capabilities, capability) >= 0;
}

public sealed record AgentResponse(
    bool Ok,
    string Message,
    AgentStatusPayload? Status = null,
    long FreedBytes = 0,
    string? Data = null);

/// <summary>Resultado do IPC separado por categoria, para não confundir ausência, prazo, cancelamento e resposta inválida.</summary>
internal enum AgentIpcOutcome
{
    Ok,
    Unavailable,
    Timeout,
    Canceled,
    InvalidResponse,
    UntrustedServer,
    RequestRejected,
    LaunchFailed,
    ServiceFailed,
}

internal sealed record AgentIpcResult(AgentIpcOutcome Outcome, AgentResponse? Response = null)
{
    public static AgentIpcResult Ok(AgentResponse response) => new(AgentIpcOutcome.Ok, response);
    public static AgentIpcResult Fail(AgentIpcOutcome outcome) => new(outcome, null);
}

/// <summary>Contadores agregados por categoria; nenhuma falha esperada grava no disco a cada chamada.</summary>
internal static class AgentIpcDiagnostics
{
    private static readonly long[] Counts = new long[Enum.GetValues<AgentIpcOutcome>().Length];

    internal static void Record(AgentIpcOutcome outcome) => Interlocked.Increment(ref Counts[(int)outcome]);

    internal static long Count(AgentIpcOutcome outcome) => Interlocked.Read(ref Counts[(int)outcome]);

    internal static IReadOnlyDictionary<string, long> Snapshot()
    {
        var copy = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var outcome in Enum.GetValues<AgentIpcOutcome>())
            copy[AgentIpc.Code(outcome)] = Count(outcome);
        return copy;
    }
}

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

    public const string DefaultPipeName = "tHgOptimization.Agent.v2";
    /// <summary>Tarefa criada pelo instalador: sobe o agente como administrador no logon, sem UAC.</summary>
    public const string AgentTaskName = "tHg Optimization Agent";
    public const string AgentMutexName = @"Local\ThgOptimization.Agent.v2";
    /// <summary>Dono único do atalho do overlay: a interface viva manda "ui"; ao fechar devolve "agent".</summary>
    public const string OverlayHotkeyOwnerCommand = "overlay-hotkey-owner";
    public const string OverlayHotkeyOwnerUi = "ui";
    public const string OverlayHotkeyOwnerAgent = "agent";
    /// <summary>Capacidade anunciada no status aditivo pelos agentes que aceitam overlay-hotkey-owner.</summary>
    public const string CapabilityOverlayHotkeyOwner = "overlay-hotkey-owner";
    /// <summary>Código de saída do ThgAgent.exe quando o serviço IPC não sobe; a interface separa isso de falha de início.</summary>
    public const int AgentServiceFailureExitCode = 2;
    internal const int MaxMessageBytes = 16 * 1024;

    internal static string Code(AgentIpcOutcome outcome) => outcome switch
    {
        AgentIpcOutcome.Ok => "ok",
        AgentIpcOutcome.Unavailable => "agente-ausente",
        AgentIpcOutcome.Timeout => "prazo",
        AgentIpcOutcome.Canceled => "cancelado",
        AgentIpcOutcome.InvalidResponse => "resposta-invalida",
        AgentIpcOutcome.UntrustedServer => "servidor-nao-confiavel",
        AgentIpcOutcome.RequestRejected => "requisicao-rejeitada",
        AgentIpcOutcome.LaunchFailed => "falha-inicio",
        AgentIpcOutcome.ServiceFailed => "falha-servico",
        _ => "desconhecido",
    };

    internal static AgentIpcOutcome ClassifyEarlyExit(int exitCode) =>
        exitCode == AgentServiceFailureExitCode ? AgentIpcOutcome.ServiceFailed : AgentIpcOutcome.LaunchFailed;

    /// <summary>Testes: nada de iniciar, consultar ou comandar o agente real no pipe padrão de quem roda os testes.</summary>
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

    /// <summary>Roda a tarefa agendada do agente se ela existir e apontar para <paramref name="agentExe"/>. True se o Windows aceitou.</summary>
    internal static bool TryRunAgentTask(string agentExe)
    {
        try
        {
            string schtasks = ProcessRunner.SystemTool("schtasks.exe");
            var (qc, xml) = SecurityAudit.Run(schtasks, $"/Query /TN \"{AgentTaskName}\" /XML", 10_000);
            if (qc != 0 || !TaskRunsAgent(xml, agentExe)) return false;
            var (rc, output) = SecurityAudit.Run(schtasks, $"/Run /TN \"{AgentTaskName}\"", 10_000);
            if (rc != 0) AppLog.Warn("agent-ipc", $"schtasks /Run recusou ({rc}): {output.Trim()}");
            return rc == 0;
        }
        catch (Exception ex)
        {
            AppLog.Warn("agent-ipc", ex);
            return false;
        }
    }

    /// <summary>O XML da tarefa executa exatamente este ThgAgent.exe (com ou sem aspas, sem diferenciar maiúsculas)?</summary>
    internal static bool TaskRunsAgent(string taskXml, string agentExe)
    {
        var m = System.Text.RegularExpressions.Regex.Match(taskXml ?? "", @"<Command>\s*""?([^<""]+?)""?\s*</Command>");
        if (!m.Success) return false;
        try
        {
            return string.Equals(Path.GetFullPath(Environment.ExpandEnvironmentVariables(m.Groups[1].Value)), Path.GetFullPath(agentExe), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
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
        CancellationToken ct = default) =>
        await EnsureAgentRunningResultAsync(pipeName, elevate, parentPid, ct).ConfigureAwait(false) == AgentIpcOutcome.Ok;

    /// <summary>Mesma rotina, devolvendo a categoria da falha para diagnóstico (ausência, prazo, cancelamento, início ou serviço).</summary>
    internal static async Task<AgentIpcOutcome> EnsureAgentRunningResultAsync(
        string pipeName = DefaultPipeName,
        bool elevate = true,
        int? parentPid = null,
        CancellationToken ct = default)
    {
        if (!IsValidPipeName(pipeName)) return AgentIpcOutcome.RequestRejected;
        if (OfflineForTests && pipeName == DefaultPipeName) return AgentIpcOutcome.Unavailable;

        try
        {
            var ping = await AgentClient.PingResultAsync(pipeName, ct).ConfigureAwait(false);
            if (ping.Outcome == AgentIpcOutcome.Ok && ping.Response is { Ok: true }) return AgentIpcOutcome.Ok;
            if (ping.Outcome == AgentIpcOutcome.Canceled) return AgentIpcOutcome.Canceled;
            AgentIpcOutcome lastOutcome = ping.Outcome == AgentIpcOutcome.Ok ? AgentIpcOutcome.InvalidResponse : ping.Outcome;

            string? exe = FindAgentExe();
            if (exe == null)
                return lastOutcome is AgentIpcOutcome.Timeout or AgentIpcOutcome.UntrustedServer ? lastOutcome : AgentIpcOutcome.Unavailable;

            // Primeiro a tarefa agendada do instalador: ela sobe o agente elevado (NVMe, limpeza de RAM) sem pedir UAC.
            // Só serve se a tarefa aponta para o ThgAgent.exe desta instalação (uma cópia de desenvolvimento não usa a instalada).
            if (pipeName == DefaultPipeName && await Task.Run(() => TryRunAgentTask(exe), ct).ConfigureAwait(false))
            {
                for (int i = 0; i < 20; i++)
                {
                    await Task.Delay(200, ct).ConfigureAwait(false);
                    var scheduled = await AgentClient.PingResultAsync(pipeName, ct).ConfigureAwait(false);
                    if (scheduled.Outcome == AgentIpcOutcome.Ok && scheduled.Response is { Ok: true })
                    {
                        AppLog.Info("agent-ipc", "Agente iniciado pela tarefa agendada.");
                        return AgentIpcOutcome.Ok;
                    }
                    if (scheduled.Outcome == AgentIpcOutcome.Canceled) return AgentIpcOutcome.Canceled;
                    lastOutcome = scheduled.Outcome == AgentIpcOutcome.Ok ? AgentIpcOutcome.InvalidResponse : scheduled.Outcome;
                }
                AppLog.Warn("agent-ipc", "A tarefa agendada rodou, mas o agente não respondeu em 4 s; iniciando direto.");
            }

            Process? process;
            try
            {
                process = VerifiedLaunch.Run<Process?>(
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
                        return Process.Start(psi);
                    },
                    deleteRefused: false);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or InvalidDataException)
            {
                AppLog.Warn("agent-ipc", ex);
                return AgentIpcOutcome.LaunchFailed;
            }

            try
            {
                for (int i = 0; i < 15; i++)
                {
                    if (process is { HasExited: true })
                    {
                        AgentIpcOutcome exitOutcome = ClassifyEarlyExit(process.ExitCode);
                        if (exitOutcome == AgentIpcOutcome.ServiceFailed)
                            AppLog.Warn("agent-ipc", $"O ThgAgent encerrou com falha de serviço (código {process.ExitCode}).");
                        return exitOutcome;
                    }
                    await Task.Delay(150, ct).ConfigureAwait(false);
                    var poll = await AgentClient.PingResultAsync(pipeName, ct).ConfigureAwait(false);
                    if (poll.Outcome == AgentIpcOutcome.Ok && poll.Response is { Ok: true }) return AgentIpcOutcome.Ok;
                    if (poll.Outcome == AgentIpcOutcome.Canceled) return AgentIpcOutcome.Canceled;
                    lastOutcome = poll.Outcome == AgentIpcOutcome.Ok ? AgentIpcOutcome.InvalidResponse : poll.Outcome;
                }
            }
            finally
            {
                process?.Dispose();
            }

            return lastOutcome switch
            {
                AgentIpcOutcome.Timeout => AgentIpcOutcome.Timeout,
                AgentIpcOutcome.UntrustedServer => AgentIpcOutcome.UntrustedServer,
                AgentIpcOutcome.InvalidResponse => AgentIpcOutcome.InvalidResponse,
                _ => AgentIpcOutcome.Unavailable,
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return AgentIpcOutcome.Canceled;
        }
    }
}

public static class AgentClient
{
    private sealed class UntrustedAgentServerException : Exception { }

    private static AgentIpcResult Recorded(AgentIpcOutcome outcome, AgentResponse? response = null)
    {
        var result = response is null ? AgentIpcResult.Fail(outcome) : new AgentIpcResult(outcome, response);
        AgentIpcDiagnostics.Record(result.Outcome);
        return result;
    }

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
        var result = await SendResultAsync(command, args, pipeName, timeoutMs, ct).ConfigureAwait(false);
        return result.Response;
    }

    /// <summary>Envia pelo pipe e devolve o resultado discriminado; o conector falso dos testes substitui o NamedPipe.</summary>
    internal static async Task<AgentIpcResult> SendResultAsync(
        string command,
        Dictionary<string, string>? args = null,
        string pipeName = AgentIpc.DefaultPipeName,
        int timeoutMs = 1500,
        CancellationToken ct = default,
        Func<string, CancellationToken, Task<Stream>>? connect = null)
    {
        if (!AgentIpc.IsValidPipeName(pipeName)) return Recorded(AgentIpcOutcome.RequestRejected);
        if (AgentIpc.OfflineForTests && pipeName == AgentIpc.DefaultPipeName) return Recorded(AgentIpcOutcome.Unavailable);
        if (ct.IsCancellationRequested) return Recorded(AgentIpcOutcome.Canceled);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Math.Max(100, timeoutMs));

        Stream stream;
        try
        {
            stream = await (connect ?? ConnectPipeAsync)(pipeName, cts.Token).ConfigureAwait(false);
        }
        catch (UntrustedAgentServerException)
        {
            return Recorded(AgentIpcOutcome.UntrustedServer);
        }
        catch (OperationCanceledException)
        {
            return Recorded(ClassifyTimeout(ct, pipeName, connect is null));
        }
        catch (TimeoutException)
        {
            return Recorded(ClassifyTimeout(ct, pipeName, connect is null));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Recorded(AgentIpcOutcome.Unavailable);
        }

        await using (stream)
        {
            var result = await ExchangeCoreAsync(stream, command, args, cts.Token, ct).ConfigureAwait(false);
            return Recorded(result.Outcome, result.Response);
        }
    }

    private static AgentIpcOutcome ClassifyTimeout(CancellationToken externalCt, string pipeName, bool defaultConnector)
    {
        if (externalCt.IsCancellationRequested) return AgentIpcOutcome.Canceled;
        if (defaultConnector && !IsPipePresent(pipeName)) return AgentIpcOutcome.Unavailable;
        return AgentIpcOutcome.Timeout;
    }

    private static async Task<Stream> ConnectPipeAsync(string pipeName, CancellationToken ct)
    {
        // Identification: o servidor pode saber quem é o cliente, mas não agir em nome dele (sem personificação).
        var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            await client.ConnectAsync(ct).ConfigureAwait(false);
            if (pipeName == AgentIpc.DefaultPipeName && !IsTrustedAgentServer(client))
            {
                AppLog.Warn("agent-ipc", "O pipe do agente está em mãos de outro processo; requisição não enviada.");
                throw new UntrustedAgentServerException();
            }
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>Troca uma requisição e uma resposta num stream qualquer, com prazo próprio.</summary>
    internal static async Task<AgentIpcResult> ExchangeAsync(
        Stream stream,
        string command,
        Dictionary<string, string>? args = null,
        int timeoutMs = 1500,
        CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return Recorded(AgentIpcOutcome.Canceled);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Math.Max(100, timeoutMs));
        var result = await ExchangeCoreAsync(stream, command, args, cts.Token, ct).ConfigureAwait(false);
        return Recorded(result.Outcome, result.Response);
    }

    private static async Task<AgentIpcResult> ExchangeCoreAsync(
        Stream stream,
        string command,
        Dictionary<string, string>? args,
        CancellationToken token,
        CancellationToken externalCt)
    {
        try
        {
            string reqJson = JsonSerializer.Serialize(new AgentRequest(command, args), AgentJsonContext.Default.AgentRequest);
            byte[] payload = Encoding.UTF8.GetBytes(reqJson + "\n");
            if (payload.Length > AgentIpc.MaxMessageBytes) return AgentIpcResult.Fail(AgentIpcOutcome.RequestRejected);
            await stream.WriteAsync(payload, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);

            string? line = await AgentIpc.ReadBoundedLineAsync(stream, AgentIpc.MaxMessageBytes, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line)) return AgentIpcResult.Fail(AgentIpcOutcome.InvalidResponse);

            var response = JsonSerializer.Deserialize(line, AgentJsonContext.Default.AgentResponse);
            return response is null ? AgentIpcResult.Fail(AgentIpcOutcome.InvalidResponse) : AgentIpcResult.Ok(response);
        }
        catch (OperationCanceledException)
        {
            return AgentIpcResult.Fail(externalCt.IsCancellationRequested ? AgentIpcOutcome.Canceled : AgentIpcOutcome.Timeout);
        }
        catch (TimeoutException)
        {
            return AgentIpcResult.Fail(externalCt.IsCancellationRequested ? AgentIpcOutcome.Canceled : AgentIpcOutcome.Timeout);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return AgentIpcResult.Fail(AgentIpcOutcome.InvalidResponse);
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
        if (AgentIpc.OfflineForTests && pipeName == AgentIpc.DefaultPipeName) return false;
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

    internal static Task<AgentIpcResult> PingResultAsync(string pipeName = AgentIpc.DefaultPipeName, CancellationToken ct = default) =>
        SendResultAsync("ping", args: null, pipeName, 800, ct);

    public static Task<AgentResponse?> GetStatusAsync(string pipeName = AgentIpc.DefaultPipeName, CancellationToken ct = default) =>
        SendAsync("status", pipeName, 1500, ct);

    public static Task<AgentResponse?> PurgeStandbyRamAsync(string pipeName = AgentIpc.DefaultPipeName, CancellationToken ct = default) =>
        SendAsync("purge-ram", pipeName, 4000, ct);

    public static Task<AgentResponse?> SetOverlayVisibleAsync(bool visible, string pipeName = AgentIpc.DefaultPipeName, int timeoutMs = 600, CancellationToken ct = default) =>
        SendAsync(visible ? "overlay-show" : "overlay-hide", pipeName, timeoutMs, ct);

    /// <summary>
    /// Avisa o agente quem é o dono do atalho do overlay: "ui" quando a interface está viva (dona do atalho
    /// remapável) e "agent" quando a interface fecha (o agente registra o Ctrl+Shift+O fixo). Um agente 3.2.1 não
    /// conhece o comando e responde com erro; a interface segue funcionando sem a coordenação.
    /// </summary>
    public static Task<AgentResponse?> SetOverlayHotkeyOwnerAsync(
        bool uiOwns,
        string pipeName = AgentIpc.DefaultPipeName,
        int timeoutMs = 600,
        CancellationToken ct = default) =>
        SendAsync(
            AgentIpc.OverlayHotkeyOwnerCommand,
            new Dictionary<string, string>(1)
            {
                ["owner"] = uiOwns ? AgentIpc.OverlayHotkeyOwnerUi : AgentIpc.OverlayHotkeyOwnerAgent,
            },
            pipeName,
            timeoutMs,
            ct);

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

    public static Task<AgentResponse?> ReadNvmeHealthAsync(string pipeName = AgentIpc.DefaultPipeName, int timeoutMs = 1200, CancellationToken ct = default) =>
        SendAsync("nvme-health", pipeName, timeoutMs, ct);

    public static Task<AgentResponse?> ShutdownAsync(string pipeName = AgentIpc.DefaultPipeName, int timeoutMs = 300, CancellationToken ct = default) =>
        SendAsync("shutdown", pipeName, timeoutMs, ct);
}
