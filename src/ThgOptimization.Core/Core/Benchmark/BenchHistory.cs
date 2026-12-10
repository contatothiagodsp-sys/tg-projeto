using System.Globalization;
using SkiaSharp;

namespace ThgOptimization.Core.Benchmark;

/// <summary>Nomes dos testes no histórico (BenchRecord.Test) e o rótulo de cada um na tela.</summary>
public static class BenchTests
{
    public const string CpuMulti = "cpu-mult", CpuSingle = "cpu-single", GameSim = "sim", GpuGame = "gpu", Memory = "mem", Disk = "disk";

    public static string Label(string test) => test switch
    {
        CpuMulti => "CPU · render multi-core",
        CpuSingle => "CPU · render single-core",
        GameSim => "CPU de jogo · simulação",
        GpuGame => "GPU · cena de jogo",
        Memory => "Memória RAM",
        Disk => "Disco",
        _ => test,
    };
}

/// <summary>Histórico dos benchmarks (mais recente primeiro), com até 20 resultados por teste.</summary>
public static class BenchHistory
{
    public const int KeepPerTest = 20;

    public static void Add(List<BenchRecord> list, BenchRecord record)
    {
        list.Insert(0, record);
        int seen = 0;
        for (int i = 0; i < list.Count; i++)
            if (list[i].Test == record.Test && ++seen > KeepPerTest) list.RemoveAt(i--);
    }

    public static List<BenchRecord> For(IEnumerable<BenchRecord> list, string test) =>
        list.Where(r => r.Test == test).OrderByDescending(r => r.Date).ToList();

    /// <summary>Compara a nota nova com a anterior e com a melhor. Primeira vez = null.</summary>
    public static string? Compare(IEnumerable<BenchRecord> previous, string test, double score)
    {
        var old = For(previous, test);
        if (old.Count == 0 || score <= 0) return null;
        double last = old[0].Score, best = old.Max(r => r.Score);
        string Pct(double v) => (v >= 0 ? "+" : "") + v.ToString("0.#", CultureInfo.CurrentCulture) + "%";
        string text = last > 0 ? $"vs. anterior ({last:N0}): {Pct((score - last) / last * 100)}" : "";
        if (best > 0 && Math.Abs(best - last) > 0.5)
            text += $" · vs. melhor ({best:N0}): {Pct((score - best) / best * 100)}";
        else if (score > best) text += " · nova melhor nota";
        return text;
    }
}

/// <summary>Cartão para compartilhar (PNG 1200×630, tamanho de prévia de link), com a nota, o PC e a comparação.</summary>
public static class ShareCard
{
    public const int Width = 1200, Height = 630;

    public static byte[] Render(string test, double score, string scoreUnit, IReadOnlyList<string> details, string? reference, DateTime date)
    {
        using var surface = SKSurface.Create(new SKImageInfo(Width, Height));
        var c = surface.Canvas;
        c.Clear(new SKColor(0x0E, 0x10, 0x14));
        using var accent = new SKPaint { Color = new SKColor(0x2F, 0xD4, 0x8A), IsAntialias = true };
        c.DrawRect(0, 0, 12, Height, accent);

        using var face = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;
        using var faceRegular = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;
        void Text(string s, float x, float y, float size, SKColor color, bool bold = false)
        {
            using var font = new SKFont(bold ? face : faceRegular, size);
            using var paint = new SKPaint { Color = color, IsAntialias = true };
            c.DrawText(s, x, y, font, paint);
        }

        var muted = new SKColor(0x9A, 0xA3, 0xAE);
        Text("tHg Optimization", 60, 80, 30, muted, bold: true);
        Text(BenchTests.Label(test), 60, 150, 40, SKColors.White, bold: true);
        Text(score.ToString("N0", CultureInfo.CurrentCulture), 56, 300, 140, accent.Color, bold: true);
        Text(scoreUnit, 64, 345, 30, muted);
        float y = 420;
        foreach (string d in details.Take(4)) { Text(d, 60, y, 28, SKColors.White); y += 42; }
        if (reference != null) Text(reference, 60, Math.Max(y + 10, 560), 24, muted);
        Text(date.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture), Width - 220, 80, 26, muted);

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Grava em Imagens\tHg Optimization e devolve o caminho.</summary>
    public static string Save(byte[] png, string test, DateTime date, string? folderOverride = null)
    {
        string folder = folderOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "tHg Optimization");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"bench-{test}-{date:yyyyMMdd-HHmmss}.png");
        File.WriteAllBytes(path, png);
        return path;
    }
}
