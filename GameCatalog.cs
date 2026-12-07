using System.Text.RegularExpressions;

namespace ThgOptimization;

/// <summary>
/// Jogo do catálogo. Valores de referência APROXIMADOS (compilados de benchmarks públicos) usados só
/// pela estimativa local, quando a API da HowManyFPS não está configurada:
/// GpuRef = FPS médio em 1080p/Alto numa RTX 4070 (índice 100); CpuCap = teto de FPS limitado pela CPU
/// num Ryzen 7 7700X (índice 100); EngineCap = trava de FPS do próprio jogo (0 = sem trava).
/// </summary>
public record GameInfo(string Name, string Genre, double GpuRef, double CpuCap, double EngineCap = 0);

public enum Bottleneck { None, Gpu, Cpu, Engine }

public record FpsEstimate(double Avg, double Low1, Bottleneck Limiter);

public static class GameCatalog
{
    public static readonly GameInfo[] Games =
    {
        new("Counter-Strike 2", "FPS competitivo", 340, 420),
        new("Valorant", "FPS competitivo", 600, 650),
        new("Fortnite", "Battle royale", 160, 250),
        new("League of Legends", "MOBA", 420, 480),
        new("Dota 2", "MOBA", 260, 280),
        new("Apex Legends", "Battle royale", 220, 300),
        new("PUBG: Battlegrounds", "Battle royale", 180, 220),
        new("Call of Duty: Black Ops 6", "FPS", 140, 220),
        new("Call of Duty: Warzone", "Battle royale", 130, 200),
        new("Battlefield 6", "FPS", 120, 170),
        new("Rainbow Six Siege", "FPS tático", 350, 430),
        new("Overwatch 2", "FPS heroico", 280, 380),
        new("Marvel Rivals", "FPS heroico", 110, 160),
        new("Rocket League", "Esporte", 400, 450),
        new("EA Sports FC 25", "Esporte", 220, 260),
        new("Minecraft", "Sandbox", 300, 340),
        new("GTA V", "Mundo aberto", 160, 190),
        new("Red Dead Redemption 2", "Mundo aberto", 95, 160),
        new("Cyberpunk 2077", "RPG mundo aberto", 95, 150),
        new("The Witcher 3: Wild Hunt", "RPG", 120, 160),
        new("Elden Ring", "RPG de ação", 110, 140, 60),
        new("Baldur's Gate 3", "RPG", 110, 120),
        new("Hogwarts Legacy", "RPG de ação", 90, 120),
        new("Starfield", "RPG espacial", 65, 90),
        new("Black Myth: Wukong", "Ação", 70, 140),
        new("Alan Wake 2", "Terror / ação", 60, 140),
        new("God of War Ragnarök", "Ação", 110, 170),
        new("Forza Horizon 5", "Corrida", 140, 200),
        new("Helldivers 2", "Cooperativo", 90, 110),
        new("Monster Hunter Wilds", "Ação", 60, 85),
        new("Assassin's Creed Shadows", "Ação mundo aberto", 65, 110),
        new("Borderlands 4", "Looter shooter", 55, 110),
    };

    private static readonly (string Key, double Index)[] GpuIndex =
    {
        ("RTX 5090 Laptop", 195), ("RTX 5080 Laptop", 135), ("RTX 5070 Ti Laptop", 110), ("RTX 5070 Laptop", 85), ("RTX 5060 Laptop", 68), ("RTX 5050 Laptop", 46),
        ("RTX 5090", 265), ("RTX 5080", 175), ("RTX 5070 Ti", 150), ("RTX 5070", 118), ("RTX 5060 Ti", 95), ("RTX 5060", 85), ("RTX 5050", 54),
        ("RTX 4090 Laptop", 152), ("RTX 4080 Laptop", 130), ("RTX 4070 Laptop", 78), ("RTX 4060 Laptop", 58), ("RTX 4050 Laptop", 45),
        ("RTX 4090", 210), ("RTX 4080 SUPER", 160), ("RTX 4080", 157), ("RTX 4070 Ti SUPER", 136), ("RTX 4070 Ti", 124),
        ("RTX 4070 SUPER", 116), ("RTX 4070", 100), ("RTX 4060 Ti", 82), ("RTX 4060", 70),
        ("RTX 3080 Ti Laptop", 94), ("RTX 3080 Laptop", 86), ("RTX 3070 Ti Laptop", 78), ("RTX 3070 Laptop", 70), ("RTX 3060 Laptop", 50), ("RTX 3050 Ti Laptop", 34), ("RTX 3050 Laptop", 30),
        ("RTX 3090 Ti", 135), ("RTX 3090", 125), ("RTX 3080 Ti", 122), ("RTX 3080", 112), ("RTX 3070 Ti", 92), ("RTX 3070", 86),
        ("RTX 3060 Ti", 78), ("RTX 3060", 60), ("RTX 3050 6GB", 32), ("RTX 3050", 40),
        ("RTX 2080 Mobile", 54), ("RTX 2070 Mobile", 47), ("RTX 2060 Mobile", 40),
        ("RTX 2080 Ti", 84), ("RTX 2080 SUPER", 72), ("RTX 2080", 68), ("RTX 2070 SUPER", 64), ("RTX 2070", 57), ("RTX 2060 SUPER", 56), ("RTX 2060", 48),
        ("GTX 1660 Ti Mobile", 33), ("GTX 1650 Ti Mobile", 23),
        ("GTX 1660 Ti", 41), ("GTX 1660 SUPER", 40), ("GTX 1660", 38), ("GTX 1650 SUPER", 35), ("GTX 1650", 28),
        ("GTX 1080 Ti", 54), ("GTX 1080", 44), ("GTX 1070 Ti", 41), ("GTX 1070", 37), ("GTX 1060", 29), ("GTX 1050 Ti", 20), ("GTX 1050", 17),
        ("GTX 980 Ti", 38), ("GTX 980", 31), ("GTX 970", 26), ("GTX 960", 18), ("GTX 750 Ti", 11),
        ("RX 9070 XT", 160), ("RX 9070", 140), ("RX 9060 XT", 88),
        ("RX 7900 XTX", 170), ("RX 7900 XT", 150), ("RX 7900 GRE", 128),
        ("RX 7800 XT", 115), ("RX 7700 XT", 98), ("RX 7700S", 58), ("RX 7600M", 50), ("RX 7600S", 46), ("RX 7600 XT", 72), ("RX 7600", 70),
        ("RX 6950 XT", 125), ("RX 6900 XT", 118), ("RX 6800M", 78), ("RX 6800 XT", 112), ("RX 6800", 98),
        ("RX 6750 XT", 88), ("RX 6700 XT", 82), ("RX 6700M", 62), ("RX 6700", 72), ("RX 6650 XT", 69), ("RX 6600 XT", 66), ("RX 6600M", 49), ("RX 6600", 58), ("RX 6500 XT", 34), ("RX 6400", 28),
        ("RX 5700 XT", 62), ("RX 5700", 55), ("RX 5600 XT", 52), ("RX 5500 XT", 35),
        ("RX Vega 64", 44), ("RX Vega 56", 39), ("RX 590", 33), ("RX 580", 29), ("RX 570", 25), ("RX 560", 14), ("RX 550", 9), ("RX 480", 27), ("RX 470", 24), ("RX 460", 12),
        ("Radeon 890M", 26), ("Radeon 880M", 22), ("Radeon 780M", 20), ("Radeon 760M", 15), ("Radeon 680M", 16), ("Radeon 660M", 12), ("Radeon Vega 8", 8), ("Radeon(TM) Graphics", 6), ("Radeon Graphics", 6),
        ("Arc B580", 80), ("Arc B570", 70), ("Arc A770", 68), ("Arc A750", 62), ("Arc A580", 52), ("Arc A380", 26), ("Arc A310", 20), ("Arc 140V", 22), ("Arc 130V", 18), ("Arc Graphics", 18), ("Iris Xe", 10), ("UHD 770", 7),
    };

    private static readonly (string Key, double Index)[] CpuIndex =
    {
        ("9950X3D", 138), ("9800X3D", 140), ("7950X3D", 126), ("7900X3D", 124), ("7800X3D", 128), ("5800X3D", 95), ("5700X3D", 90),
        ("9950X", 112), ("9900X", 110), ("9700X", 108), ("9600X", 104), ("7950X", 104), ("7900X", 102), ("7700X", 100),
        ("7700", 97), ("7600X", 96), ("7600", 93), ("7500F", 91),
        ("5950X", 82), ("5900X", 81), ("5800X", 80), ("5700X", 77), ("5600X", 76), ("5600G", 64), ("5600", 73), ("5500", 63),
        ("3900X", 65), ("3700X", 62), ("3600X", 61), ("3600", 59), ("2700X", 48), ("2600", 45), ("1600", 38),
        ("285K", 112), ("265K", 108), ("245K", 100), ("185H", 82), ("155H", 78),
        ("14900K", 116), ("14700K", 112), ("14600K", 104), ("14400", 85),
        ("13900K", 113), ("13700K", 108), ("13600K", 101), ("13400", 84),
        ("12900K", 98), ("12700K", 95), ("12600K", 90), ("12400", 78), ("12100", 68),
        ("11900K", 80), ("11700K", 78), ("11600K", 75), ("11400", 68),
        ("10900K", 77), ("10700K", 74), ("10600K", 71), ("10400", 62), ("9900K", 72), ("9700K", 68), ("9400", 53),
        ("E5-2680 v4", 46), ("E5-2670 v3", 40),
    };

    public static double? GpuPerf(string gpuName)
    {
        var hit = LookupWithKey(GpuIndex, gpuName) ?? LookupWithKey(GpuIndex, ShortGpuName(gpuName));
        if (hit is not { } match) return null;
        if (IsMobileGpuName(gpuName) && !IsMobileGpuName(match.Key) && match.Index > 35)
            return Math.Round(match.Index * 0.80);
        return match.Index;
    }

    private static bool IsMobileGpuName(string name) =>
        Regex.IsMatch(name, @"\b(Laptop|Max-Q|Mobile|Notebook)\b|\d{3,4}[MS]\b", RegexOptions.IgnoreCase);

    private static (string Key, double Index)? LookupWithKey((string Key, double Index)[] table, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string clean = Regex.Replace(name, @"\s+", " ").Trim();
        foreach (var entry in table)
            if (clean.Contains(entry.Key, StringComparison.OrdinalIgnoreCase)) return entry;
        return null;
    }

    public static double? CpuPerf(string cpuName) => Lookup(CpuIndex, cpuName);

    private static double? Lookup((string Key, double Index)[] table, string name)
    {
        var hit = table.Where(t => name.Contains(t.Key, StringComparison.OrdinalIgnoreCase))
                       .OrderByDescending(t => t.Key.Length).FirstOrDefault();
        return hit.Key == null ? null : hit.Index;
    }

    public static double ResolutionFactor(string res) => res switch
    {
        "2560x1440" => 0.72, "3840x2160" => 0.42, _ => 1.0
    };

    public static double PresetFactor(string preset) => preset switch
    {
        "Baixo" => 1.6, "Médio" => 1.3, "Ultra" => 0.82, _ => 1.0
    };

    public static double UpscalingFactor(string upscaling, string res) => upscaling switch
    {
        "Quality" => res == "1920x1080" ? 1.25 : 1.4,
        "Performance" => res == "1920x1080" ? 1.45 : 1.75,
        _ => 1.0
    };

    public static FpsEstimate Estimate(GameInfo g, double gpuIdx, double cpuIdx, string res, string preset, string upscaling)
    {
        double gpuFps = g.GpuRef * gpuIdx / 100 * ResolutionFactor(res) * PresetFactor(preset) * UpscalingFactor(upscaling, res);
        double cpuFps = g.CpuCap * cpuIdx / 100 * (preset == "Baixo" ? 1.1 : preset == "Ultra" ? 0.95 : 1.0);

        double fps = Math.Min(gpuFps, cpuFps);
        var limiter = gpuFps <= cpuFps ? Bottleneck.Gpu : Bottleneck.Cpu;
        if (g.EngineCap > 0 && g.EngineCap < fps) { fps = g.EngineCap; limiter = Bottleneck.Engine; }
        return new FpsEstimate(Math.Round(fps), Math.Round(fps * 0.75), limiter);
    }

    public static string ShortGpuName(string name)
    {
        string s = name.Replace("(TM)", "").Replace("(R)", "");
        foreach (var w in new[] { "NVIDIA", "GeForce", "AMD", "Intel" }) s = s.Replace(w, "");
        if (s.Contains("Radeon RX")) s = s.Replace("Radeon", "");
        s = string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (s.StartsWith("Arc") && s.EndsWith(" Graphics")) s = s[..^9];
        return s;
    }

    public static string ShortCpuName(string name)
    {
        string s = name.Replace("AMD", "").Replace("Intel(R)", "").Replace("(R)", "").Replace("(TM)", "").Replace("Core(TM)", "Core");
        int i = s.IndexOf("-Core", StringComparison.OrdinalIgnoreCase);
        if (i > 0)
        {
            int sp = s.LastIndexOf(' ', i);
            if (sp > 0) s = s[..sp];
        }
        s = s.Replace("Processor", "").Replace("CPU", "");
        s = Regex.Replace(s, @"\d+th Gen\s*", "");
        int at = s.IndexOf('@');
        if (at > 0) s = s[..at];
        return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
