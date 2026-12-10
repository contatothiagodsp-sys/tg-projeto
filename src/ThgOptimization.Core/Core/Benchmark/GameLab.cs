using System.Text;

namespace ThgOptimization.Core.Benchmark;

/// <summary>Peças da aba de medição de jogo: latência do clique à tela, conversão PresentMon → captura do Lab A/B e arquivos.</summary>
public static class GameLab
{
    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "tHgOptimization", "Capturas");

    /// <summary>
    /// "Do clique à tela": com marcadores de latência (NVIDIA Reflex / PC Latency) o PresentMon mede do clique até a imagem; sem eles,
    /// só da CPU começar o frame até a tela, que é a parte que o PC controla.
    /// </summary>
    public static string LatencyText(PresentMonSummary s)
    {
        if (s.AvgPcLatencyMs is double pcl and > 0)
            return $"Do clique à tela: {pcl:0.0} ms (medido pelos marcadores de latência do jogo). {Grade(pcl)}";
        if (s.AvgDisplayLatencyMs is double d and > 0)
            return $"Da CPU à tela: {d:0.0} ms. Este jogo não expõe marcadores de clique (NVIDIA Reflex), então o tempo do mouse e do monitor fica de fora. {Grade(d)}";
        return "Latência indisponível nesta captura (o PresentMon não recebeu os eventos de exibição).";
    }

    private static string Grade(double ms) => ms switch
    {
        < 20 => "Excelente para jogo competitivo.",
        < 35 => "Boa.",
        < 60 => "Dá para sentir em jogo competitivo: limite o FPS um pouco abaixo do máximo, ligue o Reflex/Anti-Lag e desligue o V-Sync.",
        _ => "Alta: o PC está enfileirando frames. Limite o FPS, ligue o Reflex/Anti-Lag e confira se a GPU não está a 99%.",
    };

    /// <summary>Tempos entre frames (ms) → instantes acumulados, o formato que FrameAnalysis.Analyze espera.</summary>
    public static List<double> Timestamps(IReadOnlyList<double> frameTimesMs)
    {
        var list = new List<double>(frameTimesMs.Count + 1) { 0 };
        double t = 0;
        foreach (double ft in frameTimesMs)
        {
            if (!double.IsFinite(ft) || ft < 0) continue;
            t += ft;
            list.Add(t);
        }
        return list;
    }

    public static BenchmarkSession Session(string game, DateTime start, IReadOnlyList<double> frameTimesMs, string label, string experimentId, string slot) =>
        BenchmarkSession.From(FrameAnalysis.Analyze(game, start, Timestamps(frameTimesMs)), label, experimentId, slot);

    public static string SaveText(string name, string text, string? folder = null)
    {
        folder ??= Folder;
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, text, new UTF8Encoding(true));
        return path;
    }

    public static string SafeName(string game) => Intelligence.IntelligenceHtmlReport.SafeSlug(game);
}
