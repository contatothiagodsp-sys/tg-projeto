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
}
