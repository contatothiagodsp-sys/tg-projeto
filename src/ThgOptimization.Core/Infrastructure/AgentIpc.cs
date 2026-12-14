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
    bool Elevated = false);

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
    internal const int MaxMessageBytes = 16 * 1024;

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
        CancellationToken ct = default)
    {
        if (!IsValidPipeName(pipeName) || (OfflineForTests && pipeName == DefaultPipeName)) return false;
        if (await AgentClient.PingAsync(pipeName, ct).ConfigureAwait(false) is { Ok: true }) return true;
        string? exe = FindAgentExe();
        if (exe == null) return false;

        // Primeiro a tarefa agendada do instalador: ela sobe o agente elevado (NVMe, limpeza de RAM) sem pedir UAC.
        // Só serve se a tarefa aponta para o ThgAgent.exe desta instalação (uma cópia de desenvolvimento não usa a instalada).
        if (pipeName == DefaultPipeName && await Task.Run(() => TryRunAgentTask(exe), ct).ConfigureAwait(false))
        {
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(200, ct).ConfigureAwait(false);
                if (await AgentClient.PingAsync(pipeName, ct).ConfigureAwait(false) is { Ok: true })
                {
                    AppLog.Info("agent-ipc", "Agente iniciado pela tarefa agendada.");
                    return true;
                }
            }
            AppLog.Warn("agent-ipc", "A tarefa agendada rodou, mas o agente não respondeu em 4 s; iniciando direto.");
        }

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
        if (!AgentIpc.IsValidPipeName(pipeName) || (AgentIpc.OfflineForTests && pipeName == AgentIpc.DefaultPipeName)) return null;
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

            string? line = await AgentIpc.ReadBoundedLineAsync(client, AgentIpc.MaxMessageBytes, cts.Token).ConfigureAwait(false);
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
