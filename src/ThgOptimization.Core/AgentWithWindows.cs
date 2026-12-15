using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Xml.Linq;
using ThgOptimization.Infrastructure;

namespace ThgOptimization;

/// <summary>Resultado de ligar ou desligar "Iniciar o agente com o Windows".</summary>
public readonly record struct AgentWithWindowsResult(bool Ok, bool Enabled, string? Message = null)
{
    public static AgentWithWindowsResult Success(bool enabled) => new(true, enabled);

    public static AgentWithWindowsResult Failure(bool enabled, string message) => new(false, enabled, message);
}

/// <summary>
/// Acesso à tarefa agendada do agente por trás de "Iniciar o agente com o Windows".
/// Os testes injetam uma implementação falsa e nunca consultam nem alteram a tarefa real.
/// </summary>
public interface IAgentWithWindowsBackend
{
    /// <summary>Estado lido da tarefa real: true ligada, false desligada, null quando a tarefa não existe ou não pôde ser lida.</summary>
    bool? IsEnabled();

    /// <summary>Altera a tarefa com elevação (um pedido de UAC). True quando o Windows aceitou.</summary>
    bool SetEnabled(bool enabled);
}

/// <summary>
/// "Iniciar o agente com o Windows": lê e altera a tarefa agendada "tHg Optimization Agent" do instalador.
/// Desligar/ligar usa schtasks /Change /TN "tHg Optimization Agent" /DISABLE|/ENABLE com elevação (runas),
/// o mesmo mecanismo de UAC que o app já usa para iniciar o agente.
/// </summary>
public static class AgentWithWindows
{
    public const string TaskName = AgentIpc.AgentTaskName;
    public const string ChangeArgumentsEnable = "/Change /TN \"tHg Optimization Agent\" /ENABLE";
    public const string ChangeArgumentsDisable = "/Change /TN \"tHg Optimization Agent\" /DISABLE";
    public const int ElevatedChangeTimeoutMilliseconds = 120_000;

    public static string ChangeArguments(bool enabled) =>
        enabled ? ChangeArgumentsEnable : ChangeArgumentsDisable;

    internal static ProcessStartInfo BuildElevatedChangeStartInfo(bool enabled) => new(ProcessRunner.SystemTool("schtasks.exe"))
    {
        Arguments = ChangeArguments(enabled),
        UseShellExecute = true,
        Verb = "runas",
        CreateNoWindow = true,
        WindowStyle = ProcessWindowStyle.Hidden,
    };

    /// <summary>Lê &lt;Settings&gt;&lt;Enabled&gt; do XML da tarefa; sem o elemento, a tarefa é considerada ligada (padrão do instalador).</summary>
    internal static bool? ParseTaskEnabled(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            var doc = XDocument.Parse(xml.TrimStart('\uFEFF'));
            var settings = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Settings");
            if (settings == null) return true;
            var enabled = settings.Elements().FirstOrDefault(e => e.Name.LocalName == "Enabled");
            if (enabled == null) return true;
            return !string.Equals(enabled.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException)
        {
            AppLog.Debug("inicializacao", ex);
            return null;
        }
    }

    public static bool IsEnabled(IAgentWithWindowsBackend backend)
    {
        try { return backend.IsEnabled() == true; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException or Win32Exception or InvalidOperationException)
        {
            AppLog.Debug("inicializacao", ex);
            return false;
        }
    }

    public static AgentWithWindowsResult SetEnabled(IAgentWithWindowsBackend backend, bool enabled)
    {
        try
        {
            if (backend.SetEnabled(enabled))
                return AgentWithWindowsResult.Success(enabled);
            bool current = ReadStateSafely(backend, fallback: !enabled);
            if (current == enabled)
                return AgentWithWindowsResult.Success(enabled);
            return AgentWithWindowsResult.Failure(current,
                "Não foi possível alterar a opção \"Iniciar o agente com o Windows\": o Windows recusou a alteração da tarefa agendada \"tHg Optimization Agent\". Autorize a elevação e tente de novo.");
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException or SecurityException or IOException or InvalidOperationException)
        {
            bool current = ReadStateSafely(backend, fallback: !enabled);
            return AgentWithWindowsResult.Failure(current,
                "Não foi possível alterar a opção \"Iniciar o agente com o Windows\": " + Describe(ex));
        }
    }

    private static bool ReadStateSafely(IAgentWithWindowsBackend backend, bool fallback)
    {
        try { return backend.IsEnabled() == true; }
        catch (Exception ex)
        {
            AppLog.Debug("inicializacao", ex);
            return fallback;
        }
    }

    private static string Describe(Exception ex) =>
        ex is Win32Exception { NativeErrorCode: 1223 }
            ? "a janela de permissão do administrador (UAC) foi cancelada."
            : ex.Message.TrimEnd('.') + ".";
}

/// <summary>Implementação real: consulta o XML da tarefa e altera com schtasks elevado (runas).</summary>
public sealed class WindowsAgentWithWindowsBackend : IAgentWithWindowsBackend
{
    public static WindowsAgentWithWindowsBackend Instance { get; } = new();

    public bool? IsEnabled()
    {
        if (AgentIpc.OfflineForTests) return null;
        try
        {
            var (code, xml) = SecurityAudit.Run(ProcessRunner.SystemTool("schtasks.exe"),
                $"/Query /TN \"{AgentWithWindows.TaskName}\" /XML", 10_000);
            if (code != 0) return null;
            return AgentWithWindows.ParseTaskEnabled(xml ?? "") ?? true;
        }
        catch (Exception ex)
        {
            AppLog.Debug("inicializacao", ex);
            return null;
        }
    }

    public bool SetEnabled(bool enabled)
    {
        if (AgentIpc.OfflineForTests) return false;
        using var process = Process.Start(AgentWithWindows.BuildElevatedChangeStartInfo(enabled));
        if (process == null) return false;
        if (!process.WaitForExit(AgentWithWindows.ElevatedChangeTimeoutMilliseconds)) return false;
        return process.ExitCode == 0;
    }
}
