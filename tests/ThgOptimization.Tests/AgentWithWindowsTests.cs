using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using ThgOptimization;
using ThgOptimization.Infrastructure;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Falso de "Iniciar o agente com o Windows": nenhum teste consulta nem altera a tarefa agendada real.</summary>
internal sealed class FakeAgentWithWindowsBackend : IAgentWithWindowsBackend
{
    public bool? Enabled = true;
    public readonly List<bool> SetCalls = new();
    public Func<bool, bool>? SetResult;
    public Exception? SetThrows;
    public int IsEnabledCalls;

    public bool? IsEnabled()
    {
        IsEnabledCalls++;
        return Enabled;
    }

    public bool SetEnabled(bool enabled)
    {
        SetCalls.Add(enabled);
        if (SetThrows != null) throw SetThrows;
        var result = SetResult?.Invoke(enabled) ?? true;
        if (result) Enabled = enabled;
        return result;
    }
}

public class AgentWithWindowsTests
{
    [Theory]
    [InlineData(true, "/Change /TN \"tHg Optimization Agent\" /ENABLE")]
    [InlineData(false, "/Change /TN \"tHg Optimization Agent\" /DISABLE")]
    public void Comandos_enable_e_disable_sao_montados_certos(bool enabled, string expected)
    {
        Assert.Equal(expected, AgentWithWindows.ChangeArguments(enabled));

        var psi = AgentWithWindows.BuildElevatedChangeStartInfo(enabled);
        Assert.True(psi.UseShellExecute);
        Assert.Equal("runas", psi.Verb);
        Assert.Equal(expected, psi.Arguments);
        Assert.Equal(ProcessRunner.SystemTool("schtasks.exe"), psi.FileName);
        Assert.Equal(120_000, AgentWithWindows.ElevatedChangeTimeoutMilliseconds);
    }

    [Fact]
    public void Estado_da_tarefa_e_lido_do_xml()
    {
        const string enabledXml = """
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>
              <Settings><Enabled>true</Enabled><AllowStartIfOnBatteries>true</AllowStartIfOnBatteries></Settings>
            </Task>
            """;
        const string disabledXml = """
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>
              <Settings><Enabled>false</Enabled></Settings>
            </Task>
            """;

        Assert.True(AgentWithWindows.ParseTaskEnabled(enabledXml));
        Assert.False(AgentWithWindows.ParseTaskEnabled(disabledXml));
        Assert.Null(AgentWithWindows.ParseTaskEnabled("não é xml"));
        Assert.Null(AgentWithWindows.ParseTaskEnabled(""));
    }

    [Fact]
    public void Ligar_e_desligar_chamam_o_backend_e_leem_o_estado()
    {
        var backend = new FakeAgentWithWindowsBackend { Enabled = null };
        Assert.False(AgentWithWindows.IsEnabled(backend));

        var on = AgentWithWindows.SetEnabled(backend, true);
        Assert.True(on.Ok);
        Assert.True(on.Enabled);
        Assert.Equal(new[] { true }, backend.SetCalls);
        Assert.True(AgentWithWindows.IsEnabled(backend));

        var off = AgentWithWindows.SetEnabled(backend, false);
        Assert.True(off.Ok);
        Assert.False(off.Enabled);
        Assert.Equal(new[] { true, false }, backend.SetCalls);
        Assert.False(AgentWithWindows.IsEnabled(backend));
    }

    [Fact]
    public void Falha_sem_elevacao_devolve_mensagem_em_portugues()
    {
        var backend = new FakeAgentWithWindowsBackend
        {
            Enabled = true,
            SetResult = _ => false,
        };

        var result = AgentWithWindows.SetEnabled(backend, false);

        Assert.False(result.Ok);
        Assert.True(result.Enabled);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.Contains("Não foi possível alterar a opção \"Iniciar o agente com o Windows\"", result.Message);
        Assert.Contains("elevação", result.Message);
        Assert.True(AgentWithWindows.IsEnabled(backend));
    }

    [Fact]
    public void UAC_cancelado_devolve_mensagem_explicando()
    {
        var backend = new FakeAgentWithWindowsBackend
        {
            Enabled = true,
            SetThrows = new Win32Exception(1223, "A operação foi cancelada pelo usuário."),
        };

        var result = AgentWithWindows.SetEnabled(backend, false);

        Assert.False(result.Ok);
        Assert.True(result.Enabled);
        Assert.Contains("Não foi possível alterar a opção \"Iniciar o agente com o Windows\"", result.Message);
        Assert.Contains("UAC", result.Message);
        Assert.Contains("cancelada", result.Message);
    }

    [Fact]
    public void Falha_de_permissao_do_backend_tambem_vira_mensagem()
    {
        var backend = new FakeAgentWithWindowsBackend
        {
            Enabled = false,
            SetThrows = new UnauthorizedAccessException("Acesso negado."),
        };

        var result = AgentWithWindows.SetEnabled(backend, true);

        Assert.False(result.Ok);
        Assert.False(result.Enabled);
        Assert.Contains("Não foi possível alterar a opção \"Iniciar o agente com o Windows\"", result.Message);
        Assert.Contains("Acesso negado", result.Message);
    }

    [Fact]
    public void Prazo_vencido_rele_o_estado_real_em_vez_de_afirmar_falha()
    {
        var backend = new FakeAgentWithWindowsBackend { Enabled = true };
        backend.SetResult = enabled =>
        {
            backend.Enabled = enabled;
            return false;
        };
        backend.IsEnabledCalls = 0;

        var result = AgentWithWindows.SetEnabled(backend, false);

        Assert.True(result.Ok);
        Assert.False(result.Enabled);
        Assert.Equal(new[] { false }, backend.SetCalls);
        Assert.Equal(1, backend.IsEnabledCalls);
    }
}
