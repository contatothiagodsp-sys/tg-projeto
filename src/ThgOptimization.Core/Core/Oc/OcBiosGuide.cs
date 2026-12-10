namespace ThgOptimization.Core.Oc;

public sealed record BiosGuideStep(string Number, string Title, string Where, string Text);

/// <summary>Guia de overclock na BIOS para a placa-mãe e a CPU deste PC (o mesmo da aba OC da 2.4.0). Só texto: nada é gravado.</summary>
public static class OcBiosGuide
{
    public static string Title(string maker, string model, string cpu)
    {
        string board = ((IsGigabyte(maker) ? "Gigabyte" : maker.Split(' ').FirstOrDefault() ?? "") + " " + model).Trim();
        return $"GUIA: OVERCLOCK NA BIOS · {board} · {cpu}".ToUpperInvariant();
    }

    private static bool IsGigabyte(string m) => m.Contains("Gigabyte", StringComparison.OrdinalIgnoreCase);
    private static bool IsAsus(string m) => m.Contains("ASUS", StringComparison.OrdinalIgnoreCase);
    private static bool IsMsi(string m) => m.Contains("Micro-Star", StringComparison.OrdinalIgnoreCase) || m.Contains("MSI", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<BiosGuideStep> Steps(string maker, string cpu)
    {
        bool giga = IsGigabyte(maker), asus = IsAsus(maker), msi = IsMsi(maker);
        bool ryzen = cpu.Contains("Ryzen", StringComparison.OrdinalIgnoreCase);
        string pbo = giga ? "Tweaker → Advanced CPU Settings → Precision Boost Overdrive  (ou Settings → AMD Overclocking)"
                   : asus ? "Advanced → AMD Overclocking → Precision Boost Overdrive  (ou AI Tweaker → PBO)"
                   : msi ? "OC → Advanced CPU Configuration → AMD Overclocking → Precision Boost Overdrive"
                   : "Advanced → AMD Overclocking → Precision Boost Overdrive";
        string expo = giga ? "Tweaker → Extreme Memory Profile (X.M.P.) → EXPO1"
                    : asus ? "AI Tweaker → Ai Overclock Tuner → EXPO I"
                    : msi ? "OC → A-XMP/EXPO → Profile 1"
                    : "procure EXPO / XMP no menu de memória";
        var list = new List<BiosGuideStep>
        {
            new("0", "Antes de começar", giga ? "Save & Exit → Save Profiles" : "Save & Exit → Save Profile",
                "Salve o perfil atual da BIOS. Se o PC não ligar depois de um ajuste, espere 3 tentativas (muitas placas voltam sozinhas) ou limpe a CMOS (jumper CLR_CMOS ou a bateria fora por 1 minuto)."),
            new("1", "Ative o perfil da memória (EXPO/XMP)", expo,
                "É o maior ganho em jogos para a maioria dos PCs: a RAM sai do padrão lento e vai para a velocidade da etiqueta. Teste com Validar EXPO/XMP (aba Stress)."),
        };
        if (ryzen)
        {
            list.Add(new("2", "Precision Boost Overdrive (PBO)", pbo, "Precision Boost Overdrive → Advanced. PBO Limits → Motherboard. Libera os limites de energia para o boost durar mais. Teste com o verificador."));
            list.Add(new("3", "Curve Optimizer (undervolt da CPU)", pbo + " → Curve Optimizer",
                "All Cores → Negative → 10. Teste. Se passar, tente 15, 20, 25… até falhar; volte 5 a partir de onde falhou. Depois rode o teste por núcleo: ele aponta o núcleo que não aguenta. Instabilidade de Curve Optimizer aparece muito em uso leve: use o PC por um dia e veja os erros recentes aqui."));
            list.Add(new("4", "Max CPU Boost Clock Override (opcional)", pbo, "Depois do Curve Optimizer estável: +100 MHz, teste; depois +200 MHz. Ganho pequeno; pode exigir reduzir o Curve Optimizer."));
            list.Add(new("5", "Alternativa fria: Eco Mode", pbo + " → Eco Mode", "Limita a CPU a 65 W (ou 105 W). Perde de 5 a 10% em tarefas pesadas, quase nada em jogos, e roda bem mais frio e silencioso."));
        }
        else
        {
            list.Add(new("2", "Processador Intel", "Tweaker / Ai Tweaker / OC → CPU",
                "Prefira undervolt (offset negativo de tensão) e limites de energia (PL1/PL2) a aumentar multiplicadores. Nas Core de 13ª e 14ª geração, atualize a BIOS (microcódigo 0x12B ou mais novo) antes de qualquer ajuste. Teste cada passo com o verificador."));
        }
        return list;
    }

    public static string Text(string maker, string model, string cpu) =>
        Title(maker, model, cpu) + "\n" + string.Join("\n", Steps(maker, cpu).Select(s => $"{s.Number}. {s.Title}\n   Onde: {s.Where}\n   {s.Text}"));
}
