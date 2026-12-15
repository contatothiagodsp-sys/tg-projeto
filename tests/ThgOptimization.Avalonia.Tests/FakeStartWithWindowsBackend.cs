namespace ThgOptimization.Avalonia.Tests;

/// <summary>Falso de "Iniciar com o Windows" para a suíte de UI: nunca toca o registro nem chama schtasks.</summary>
internal sealed class FakeStartWithWindowsBackend : IStartWithWindowsBackend
{
    public string? Value;
    public string? WrittenName;
    public readonly List<string> Written = new();
    public int DeletedRun;
    public bool TaskExists;
    public bool DeleteTaskResult = true;
    public int DeleteTaskCalls;
    public Action? OnLegacyTask;
    public Action? OnWrite;
    public int LegacyTaskCalls;

    public string? ReadRunValue(string name) => Value;

    public void WriteRunValue(string name, string command)
    {
        OnWrite?.Invoke();
        WrittenName = name;
        Written.Add(command);
        Value = command;
    }

    public void DeleteRunValue(string name)
    {
        DeletedRun++;
        Value = null;
    }

    public bool LegacyTaskExists()
    {
        LegacyTaskCalls++;
        OnLegacyTask?.Invoke();
        return TaskExists;
    }

    public bool DeleteLegacyTask()
    {
        DeleteTaskCalls++;
        if (!DeleteTaskResult) return false;
        TaskExists = false;
        return true;
    }
}
