using ThgOptimization.Core.Diagnostics;

namespace ThgOptimization.Tests;

public sealed class WindowsSelfTestProviderTests
{
    [Fact]
    public void Aplicar_ajuste_grava_o_original_na_instancia_de_configuracoes_injetada()
    {
        string id = "teste." + Guid.NewGuid().ToString("N");
        string originalKey = id + ".original";
        string appliedKey = id + ".aplicado";
        var injetadas = new AppSettings();
        var provider = new WindowsSelfTestProvider(injetadas);
        var tweak = new Tweak
        {
            Id = id,
            Title = "Ajuste falso",
            Read = () => false,
            PrepareBackup = s => s.TweakBackup[originalKey] = "0",
            Write = (on, s) => s.TweakBackup[appliedKey] = on ? "1" : "0",
            Restore = _ => { },
        };

        SelfTestProbeResult result = provider.ApplyTweakCore(tweak);

        Assert.Equal(SelfTestStatus.Ok, result.Status);
        Assert.True(injetadas.TweakBackup.ContainsKey(originalKey),
            "O original do ajuste deveria ser gravado na instância injetada, não numa segunda instância carregada à parte.");
        Assert.True(injetadas.TweakBackup.ContainsKey(appliedKey));
    }
}
