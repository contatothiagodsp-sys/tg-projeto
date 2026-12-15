using System.IO;
using System.Security;
using Microsoft.Win32;

namespace ThgOptimization;

/// <summary>Resultado de ligar ou desligar "Iniciar com o Windows".</summary>
public readonly record struct StartWithWindowsResult(bool Ok, bool Enabled, string? Message = null)
{
    public static StartWithWindowsResult Success(bool enabled) => new(true, enabled);

    public static StartWithWindowsResult Failure(bool enabled, string message) => new(false, enabled, message);
}

/// <summary>
/// Acesso ao Windows por trás de "Iniciar com o Windows": valor Run do usuário e a tarefa agendada antiga de mesmo nome.
/// Os testes injetam uma implementação falsa e nunca tocam o registro real nem criam ou alteram tarefa agendada.
/// </summary>
public interface IStartWithWindowsBackend
{
    string? ReadRunValue(string name);
    void WriteRunValue(string name, string command);
    void DeleteRunValue(string name);
    bool LegacyTaskExists();
    bool DeleteLegacyTask();
}

/// <summary>
/// "Iniciar com o Windows" sem administrador: valor "tHg Optimization" em HKCU\Software\Microsoft\Windows\CurrentVersion\Run
/// apontando para o executável desta instalação com --tray. Instalações antigas usavam a tarefa agendada de mesmo nome;
/// ela é lida como ligada e apagada ao desligar (se o Windows negar, o usuário recebe o comando para rodar como administrador).
/// </summary>
public static class StartWithWindows
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "tHg Optimization";
    public const string LegacyTaskName = "tHg Optimization";
    public const string TrayArgument = "--tray";
    public const string LegacyTaskDeleteCommand = "schtasks /Delete /TN \"tHg Optimization\" /F";

    public const string LegacyTaskDeniedMessage =
        "O Windows não permitiu apagar a tarefa agendada antiga \"tHg Optimization\" por falta de permissão. " +
        "Abra o Prompt de Comando como administrador e execute: " + LegacyTaskDeleteCommand;

    /// <summary>Linha de comando do valor Run: o caminho entre aspas e o argumento que abre direto na bandeja.</summary>
    public static string CommandLine(string exePath) => $"\"{exePath}\" {TrayArgument}";

    /// <summary>Leitura rápida só do valor Run, sem consultar a tarefa agendada antiga.</summary>
    public static bool IsEnabledFromRun(IStartWithWindowsBackend backend) =>
        backend.ReadRunValue(ValueName) != null;

    public static bool IsEnabled(IStartWithWindowsBackend backend) =>
        IsEnabledFromRun(backend) || backend.LegacyTaskExists();

    public static StartWithWindowsResult SetEnabled(IStartWithWindowsBackend backend, bool enabled, string exePath)
    {
        try
        {
            if (enabled)
            {
                backend.WriteRunValue(ValueName, CommandLine(exePath));
                return StartWithWindowsResult.Success(true);
            }
            backend.DeleteRunValue(ValueName);
            if (backend.LegacyTaskExists() && !backend.DeleteLegacyTask())
                return StartWithWindowsResult.Failure(true, LegacyTaskDeniedMessage);
            return StartWithWindowsResult.Success(false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            bool stillEnabled;
            try { stillEnabled = IsEnabled(backend); }
            catch (Exception readEx)
            {
                Infrastructure.AppLog.Debug("inicializacao", readEx);
                stillEnabled = !enabled;
            }
            return StartWithWindowsResult.Failure(stillEnabled,
                "Não foi possível alterar a opção \"Iniciar com o Windows\": " + ex.Message.TrimEnd('.') + ".");
        }
    }
}

/// <summary>Guarda o resultado da consulta da tarefa antiga durante a sessão, até o próprio app apagá-la.</summary>
public sealed class LegacyTaskCache
{
    private readonly Func<bool> _query;
    private readonly object _gate = new();
    private int _state;

    public LegacyTaskCache(Func<bool> query) => _query = query;

    public bool Exists()
    {
        int state = Volatile.Read(ref _state);
        if (state != 0) return state == 2;
        lock (_gate)
        {
            state = _state;
            if (state != 0) return state == 2;
            bool exists = _query();
            Volatile.Write(ref _state, exists ? 2 : 1);
            return exists;
        }
    }

    public void MarkDeleted() => Volatile.Write(ref _state, 1);
}

/// <summary>Implementação real: HKCU\...\Run e a tarefa agendada legada consultada/apagada por schtasks.</summary>
public sealed class WindowsStartupBackend : IStartWithWindowsBackend
{
    private readonly LegacyTaskCache _legacyTaskCache;

    public WindowsStartupBackend() => _legacyTaskCache = new LegacyTaskCache(QueryLegacyTaskExists);

    public static WindowsStartupBackend Instance { get; } = new();

    public string? ReadRunValue(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartWithWindows.RunKeyPath);
            return key?.GetValue(name) as string;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            Infrastructure.AppLog.Debug("inicializacao", ex);
            return null;
        }
    }

    public void WriteRunValue(string name, string command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartWithWindows.RunKeyPath);
        if (key == null) throw new UnauthorizedAccessException("A chave Run do usuário não pôde ser aberta.");
        key.SetValue(name, command, RegistryValueKind.String);
    }

    public void DeleteRunValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartWithWindows.RunKeyPath, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    private bool QueryLegacyTaskExists()
    {
        var (code, _) = SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("schtasks.exe"),
            $"/Query /TN \"{StartWithWindows.LegacyTaskName}\"", 10_000);
        return code == 0;
    }

    public bool LegacyTaskExists()
    {
        try
        {
            return _legacyTaskCache.Exists();
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Debug("inicializacao", ex);
            return false;
        }
    }

    public bool DeleteLegacyTask()
    {
        try
        {
            var (code, _) = SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("schtasks.exe"),
                $"/Delete /TN \"{StartWithWindows.LegacyTaskName}\" /F", 10_000);
            if (code != 0) return false;
            _legacyTaskCache.MarkDeleted();
            return true;
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Debug("inicializacao", ex);
            return false;
        }
    }
}
