using System.IO;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

/// <summary>Quem a UI aceita como agente no pipe padrão: o ThgAgent.exe da pasta do app, e nada mais.</summary>
public sealed class AgentIpcTrustTests
{
    [Fact]
    public void Agente_da_pasta_do_app_e_aceito_em_qualquer_caixa()
    {
        string expected = Path.Combine(AppContext.BaseDirectory, "ThgAgent.exe");
        Assert.True(AgentClient.IsExpectedAgentImage(expected));
        Assert.True(AgentClient.IsExpectedAgentImage(expected.ToUpperInvariant()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"C:\Users\x\AppData\Local\Temp\ThgAgent.exe")]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    public void Qualquer_outro_processo_e_recusado(string? image) =>
        Assert.False(AgentClient.IsExpectedAgentImage(image));

    [Fact]
    public void Mesmo_nome_em_outra_pasta_e_recusado()
    {
        string other = Path.Combine(Path.GetTempPath(), "outra-pasta", "ThgAgent.exe");
        Assert.False(AgentClient.IsExpectedAgentImage(other));
    }

    [Theory]
    [InlineData(@"<Exec><Command>""C:\Program Files\tHg Optimization\ThgAgent.exe""</Command></Exec>", true)]
    [InlineData(@"<Exec><Command>C:\PROGRAM FILES\tHg Optimization\thgagent.exe</Command></Exec>", true)]
    [InlineData(@"<Exec><Command>C:\Temp\ThgAgent.exe</Command></Exec>", false)]
    [InlineData(@"<Exec><Arguments>x</Arguments></Exec>", false)]
    [InlineData("", false)]
    public void Tarefa_agendada_so_vale_se_rodar_este_agente(string xml, bool expected) =>
        Assert.Equal(expected, AgentIpc.TaskRunsAgent(xml, @"C:\Program Files\tHg Optimization\ThgAgent.exe"));

    [Fact]
    public void Status_le_elevado_e_aceita_agente_antigo_sem_o_campo()
    {
        const string novo = """{"ok":true,"message":"ok","status":{"pid":7,"workingSetMb":1,"privateMb":2,"uptimeSeconds":3,"totalRamMb":4,"availRamMb":5,"version":"3.1.1","elevated":true}}""";
        const string antigo = """{"ok":true,"message":"ok","status":{"pid":7,"workingSetMb":1,"privateMb":2,"uptimeSeconds":3,"totalRamMb":4,"availRamMb":5,"version":"3.1.0"}}""";
        Assert.True(System.Text.Json.JsonSerializer.Deserialize(novo, AgentJsonContext.Default.AgentResponse)!.Status!.Elevated);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize(antigo, AgentJsonContext.Default.AgentResponse)!.Status!.Elevated);
    }
}
