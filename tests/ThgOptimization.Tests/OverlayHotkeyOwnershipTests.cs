using ThgOptimization.Infrastructure;
using ThgOptimization.Views;

namespace ThgOptimization.Tests;

/// <summary>A-017: dono único do atalho do overlay entre a interface e o agente, com transporte falso (pipe de teste).</summary>
public sealed class OverlayHotkeyOwnershipTests
{
    [Fact]
    public async Task Owner_command_sends_ui_when_alive_and_agent_when_closing()
    {
        string pipe = "thg-hotkey-owner-" + Guid.NewGuid().ToString("N");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var seen = new List<(string Command, string? Owner)>();
        var server = new AgentServer(pipe, (req, _) =>
        {
            seen.Add((req.Command, req.Args?.GetValueOrDefault("owner")));
            return Task.FromResult(new AgentResponse(true, "overlay-hotkey-ok"));
        });
        var run = server.RunAsync(cts.Token);

        var claimed = await AgentClient.SetOverlayHotkeyOwnerAsync(true, pipe, ct: cts.Token);
        Assert.NotNull(claimed);
        Assert.True(claimed!.Ok);

        var released = await AgentClient.SetOverlayHotkeyOwnerAsync(false, pipe, ct: cts.Token);
        Assert.NotNull(released);
        Assert.True(released!.Ok);

        cts.Cancel();
        await run;

        Assert.Equal(2, seen.Count);
        Assert.All(seen, s => Assert.Equal(AgentIpc.OverlayHotkeyOwnerCommand, s.Command));
        Assert.Equal(AgentIpc.OverlayHotkeyOwnerUi, seen[0].Owner);
        Assert.Equal(AgentIpc.OverlayHotkeyOwnerAgent, seen[1].Owner);
    }

    [Fact]
    public async Task Previous_agent_that_rejects_the_command_does_not_break_the_client()
    {
        // Agente 3.2.1 não conhece overlay-hotkey-owner: responde erro de comando desconhecido.
        string pipe = "thg-hotkey-old-" + Guid.NewGuid().ToString("N");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = new AgentServer(pipe, (_, _) =>
            Task.FromResult(new AgentResponse(false, "Comando desconhecido.")));
        var run = server.RunAsync(cts.Token);

        var resp = await AgentClient.SetOverlayHotkeyOwnerAsync(true, pipe, ct: cts.Token);
        Assert.NotNull(resp);
        Assert.False(resp!.Ok);
        Assert.Contains("desconhecido", resp.Message);

        cts.Cancel();
        await run;
    }

    [Fact]
    public void Unavailable_hotkeys_message_names_the_shortcut_and_how_to_change_it()
    {
        var settings = new AppSettings();
        string? message = MainWindow.UnavailableHotkeysMessage([HotkeyAction.Overlay], settings);
        Assert.NotNull(message);
        Assert.Contains("Overlay de FPS", message);
        Assert.Contains("Ctrl + Shift + O", message);
        Assert.Contains("outro programa", message);
        Assert.Contains("Configurações", message);

        Assert.Null(MainWindow.UnavailableHotkeysMessage([], settings));
    }
}
