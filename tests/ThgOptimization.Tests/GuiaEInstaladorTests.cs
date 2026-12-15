using System.IO;

namespace ThgOptimization.Tests;

/// <summary>L-065 (A-065): guia e instalador explicam o que volta, o que não volta e as condições da instalação.</summary>
public class GuiaEInstaladorTests
{
    private static string LeiaMe() => File.ReadAllText(Path.Combine(RepoText.Root, "LEIA-ME.txt"));
    private static string Iss() => File.ReadAllText(Path.Combine(RepoText.Root, "installer", "tHgOptimization.iss"));

    private static string WelcomeLabel2(string iss)
    {
        int start = iss.IndexOf("ptbr.WelcomeLabel2=", StringComparison.Ordinal);
        Assert.True(start >= 0, "Mensagem de boas-vindas do instalador não encontrada.");
        start = iss.IndexOf('=', start) + 1;
        int end = iss.IndexOf('\n', start);
        return iss[start..(end < 0 ? iss.Length : end)].Trim();
    }

    [Fact]
    public void Guia_explica_requisitos_agente_desfazer_e_limites()
    {
        string doc = LeiaMe();

        Assert.Contains("17763", doc);
        Assert.Contains("privilégios de quem o abriu", doc);
        Assert.Contains("ThgAgent", doc);
        Assert.Contains("winget", doc);
        Assert.Contains("se estiver disponível", doc);

        Assert.Contains("Central de Restauração", doc);
        Assert.Contains("cache", doc, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DDU", doc);
        Assert.Contains("Desinstalar", doc);

        Assert.DoesNotContain("Tudo que o app muda pode ser desfeito", doc);
        Assert.DoesNotContain("Aceite o pedido de administrador ao abrir", doc);
    }

    [Fact]
    public void Instalador_explica_vinculo_windows_agente_pawnio_e_desfazer()
    {
        string iss = Iss();
        string welcome = WelcomeLabel2(iss);

        Assert.Contains("MinVersion=10.0.17763", iss);
        Assert.Contains("17763", welcome);
        Assert.Contains("winget", welcome);
        Assert.Contains("se estiver disponível", welcome);
        Assert.Contains("agente ThgAgent", welcome);
        Assert.Contains("administrador", welcome);
        Assert.Contains("Central de Restauração", welcome);
        Assert.Contains("cache", welcome, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DDU", welcome);
        Assert.Contains("Desinstalar", welcome);
        Assert.Contains("ConfirmUninstall", iss);
        Assert.DoesNotContain("• instalar o driver PawnIO", welcome);
    }
}
