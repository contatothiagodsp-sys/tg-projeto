namespace ThgOptimization.Avalonia.Tests;

/// <summary>Falso de "Iniciar o agente com o Windows" para a suíte de UI: nunca consulta nem altera a tarefa real.</summary>
internal sealed class FakeAgentWithWindowsBackend : IAgentWithWindowsBackend
{
    public bool? Enabled = true;
    public readonly List<bool> SetCalls = new();
    public Exception? SetThrows;
    public Action? OnSet;

    public bool? IsEnabled() => Enabled;

    public bool SetEnabled(bool enabled)
    {
        SetCalls.Add(enabled);
        OnSet?.Invoke();
        if (SetThrows != null) throw SetThrows;
        Enabled = enabled;
        return true;
    }
}
