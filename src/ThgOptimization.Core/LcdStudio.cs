using System.IO;
using SkiaSharp;

namespace ThgOptimization;

/// <summary>
/// Monta o quadro de uma tela LCD usando SkiaSharp (100% fora da thread de UI): imagem ou GIF redimensionado e cortado
/// para a resolução exata (preencher ou caber), máscara redonda nas telas redondas e os sensores por cima.
/// Gera também JPEG, BGRA e RGB565 para envio pelo protocolo de cada fabricante.
/// </summary>
public sealed class LcdStudio : IDisposable
{
    public static readonly LcdTarget[] Targets =
    {
        new("round480", "Redonda 480×480 (TURZX 2,1\"/2,8\", Lian Li HydroShift Circle)", 480, 480, true),
        new("square480", "Quadrada 480×480 (Galahad II LCD, HydroShift)", 480, 480, false),
        new("lianli400", "400×400 (Lian Li UNI FAN TL / SL LCD)", 400, 400, false),
        new("turing35", "320×480 (Turing 3,5\")", 320, 480, false),
        new("turing5", "800×480 (Turing 5\")", 800, 480, false),
        new("bar88", "480×1920 (8,8\" vertical)", 480, 1920, false),
    };

    private readonly List<(SKBitmap Frame, TimeSpan Delay)> _frames = new();
    private int _index;
    private DateTime _shownAt;
    private SKBitmap? _live;
    private SKBitmap? _rotBuf;
    private byte[] _out = Array.Empty<byte>();

    public bool Animated => _frames.Count > 1;

    /// <summary>Carrega imagem (PNG, JPEG, BMP, WebP) ou GIF animado com limite de 64 MB e composição correta de quadros.</summary>
    public void Load(string path, int maxSide = 1920)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists) throw new FileNotFoundException("Arquivo não encontrado.", path);
        if (fi.Length > 64L << 20) throw new InvalidDataException("Arquivo grande demais (máximo 64 MB).");
        Clear();

        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("Formato de imagem não suportado.");
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0) throw new InvalidDataException("Imagem vazia.");

        int frameCount = Math.Max(1, Math.Min(codec.FrameCount, 600));
        if ((long)info.Width * info.Height * frameCount > 120_000_000)
            throw new InvalidDataException("GIF grande demais (quadros demais para a memória).");

        var decodeInfo = new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        double scale = Math.Max(info.Width, info.Height) > maxSide
            ? maxSide / (double)Math.Max(info.Width, info.Height)
            : 1.0;
        int outW = Math.Max(1, (int)Math.Round(info.Width * scale));
        int outH = Math.Max(1, (int)Math.Round(info.Height * scale));
        var scaledInfo = new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul);

        if (codec.FrameCount <= 1)
        {
            using var raw = new SKBitmap(decodeInfo);
            var res = codec.GetPixels(decodeInfo, raw.GetPixels());
            if (res != SKCodecResult.Success && res != SKCodecResult.IncompleteInput)
                throw new InvalidDataException("Falha ao decodificar imagem.");
            var stored = scale < 1.0 ? raw.Resize(scaledInfo, Sampling) ?? raw.Copy() : raw.Copy();
            _frames.Add((stored, TimeSpan.Zero));
        }
        else
        {
            using var canvasBmp = new SKBitmap(decodeInfo);
            using var prevBmp = new SKBitmap(decodeInfo);
            using var frameBmp = new SKBitmap(decodeInfo);
            using var canvas = new SKCanvas(canvasBmp);
            canvas.Clear(SKColors.Transparent);

            for (int i = 0; i < frameCount; i++)
            {
                if (!codec.GetFrameInfo(i, out var fInfo)) break;
                if (fInfo.DisposalMethod == SKCodecAnimationDisposalMethod.RestorePrevious)
                    canvasBmp.CopyTo(prevBmp);

                var opts = new SKCodecOptions(i);
                var r = codec.GetPixels(decodeInfo, frameBmp.GetPixels(), opts);
                if (r != SKCodecResult.Success && r != SKCodecResult.IncompleteInput) break;

                canvas.DrawBitmap(frameBmp, 0, 0);
                var snapshot = scale < 1.0
                    ? canvasBmp.Resize(scaledInfo, Sampling) ?? canvasBmp.Copy()
                    : canvasBmp.Copy();
                int delay = Math.Max(20, fInfo.Duration);
                _frames.Add((snapshot, TimeSpan.FromMilliseconds(delay)));

                if (fInfo.DisposalMethod == SKCodecAnimationDisposalMethod.RestoreBackgroundColor)
                    canvas.Clear(SKColors.Transparent);
                else if (fInfo.DisposalMethod == SKCodecAnimationDisposalMethod.RestorePrevious)
                    prevBmp.CopyTo(canvasBmp);
            }
        }
        _shownAt = DateTime.UtcNow;
    }

    public void Clear()
    {
        foreach (var (f, _) in _frames) f.Dispose();
        _frames.Clear();
        _index = 0;
    }

    public void Dispose()
    {
        Clear();
        _live?.Dispose();
        _live = null;
        _rotBuf?.Dispose();
        _rotBuf = null;
    }

    private SKBitmap? Current()
    {
        if (_frames.Count == 0) return null;
        if (_frames.Count > 1 && DateTime.UtcNow - _shownAt >= _frames[_index].Delay)
        {
            _index = (_index + 1) % _frames.Count;
            _shownAt = DateTime.UtcNow;
        }
        return _frames[_index].Frame;
    }

    /// <summary>Desenha o quadro final na resolução da tela em um novo SKBitmap.</summary>
    public SKBitmap Render(LcdTarget t, LcdOverlayOptions o, LcdSensors s)
    {
        var bmp = new SKBitmap(t.Width, t.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        Compose(bmp, t, o, s);
        return bmp;
    }

    /// <summary>Como Render, reutilizando o buffer interno para envio contínuo sem pressão de LOH.</summary>
    public SKBitmap RenderLive(LcdTarget t, LcdOverlayOptions o, LcdSensors s)
    {
        if (_live == null || _live.Width != t.Width || _live.Height != t.Height)
        {
            _live?.Dispose();
            _live = new SKBitmap(t.Width, t.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        }
        Compose(_live, t, o, s);
        return _live;
    }

    private void Compose(SKBitmap dst, LcdTarget t, LcdOverlayOptions o, LcdSensors s)
    {
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Black);
        if (t.Round)
        {
            using var path = new SKPath();
            path.AddOval(new SKRect(0, 0, t.Width, t.Height));
            canvas.ClipPath(path, antialias: true);
        }

        if (Current() is { } img)
        {
            float sx = t.Width / (float)img.Width, sy = t.Height / (float)img.Height;
            float k = o.Fill ? Math.Max(sx, sy) : Math.Min(sx, sy);
            float w = img.Width * k, h = img.Height * k;
            float x = (t.Width - w) / 2f, y = (t.Height - h) / 2f;
            using var paint = new SKPaint { IsAntialias = true };
            canvas.DrawBitmap(img, new SKRect(x, y, x + w, y + h), paint);
        }

        DrawSensors(canvas, t, o, s);
    }

    /// <summary>Equivale ao antigo SKFilterQuality.Medium (bilinear com mipmaps) da SkiaSharp 2.</summary>
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    private static readonly SKTypeface BoldFace = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold);
    private static readonly SKTypeface SemiFace = SKTypeface.FromFamilyName("Segoe UI",
        new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright));

    private static void DrawSensors(SKCanvas canvas, LcdTarget t, LcdOverlayOptions o, LcdSensors s)
    {
        var lines = new List<(string Label, string Value)>(5);
        if (o.CpuTemp) lines.Add(("CPU", s.CpuTemp is float a ? $"{a:0}°" : "--"));
        if (o.GpuTemp) lines.Add(("GPU", s.GpuTemp is float b ? $"{b:0}°" : "--"));
        if (o.CpuLoad) lines.Add(("CPU", s.CpuLoad is float c ? $"{c:0}%" : "--"));
        if (o.GpuLoad) lines.Add(("GPU", s.GpuLoad is float d ? $"{d:0}%" : "--"));
        if (o.Clock) lines.Add(("", DateTime.Now.ToString("HH:mm")));
        if (lines.Count == 0) return;

        float size = Math.Min(t.Width, t.Height) / (lines.Count > 3 ? 7.5f : 6.0f);
        float lineH = size * 1.15f, total = lineH * lines.Count;
        float y = (t.Height - total) / 2f;

        using var bgPaint = new SKPaint { Color = new SKColor(0, 0, 0, 170), IsAntialias = true };
        using var textPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var valFont = new SKFont(BoldFace, size) { Edging = SKFontEdging.Antialias };
        using var lblFont = new SKFont(SemiFace, size * 0.42f) { Edging = SKFontEdging.Antialias };

        foreach (var (label, value) in lines)
        {
            float vW = valFont.MeasureText(value);
            float lW = label.Length > 0 ? lblFont.MeasureText(label) : 0f;
            float totalW = vW + (label.Length > 0 ? lW + size * 0.2f : 0f);
            float x = (t.Width - totalW) / 2f;
            canvas.DrawRoundRect(new SKRect(x - size * 0.25f, y, x + totalW + size * 0.25f, y + lineH * 0.95f), size * 0.2f, size * 0.2f, bgPaint);

            float baseline = y + size * 0.88f;
            if (label.Length > 0)
            {
                canvas.DrawText(label, x, baseline, SKTextAlign.Left, lblFont, textPaint);
                x += lW + size * 0.2f;
            }
            canvas.DrawText(value, x, baseline, SKTextAlign.Left, valFont, textPaint);
            y += lineH;
        }
    }

    public static byte[] ToJpeg(SKBitmap frame, int quality = 90)
    {
        using var img = SKImage.FromBitmap(frame);
        using var data = img.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(quality, 10, 100));
        return data.ToArray();
    }

    public static byte[] ToPng(SKBitmap frame)
    {
        using var img = SKImage.FromBitmap(frame);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public ArraySegment<byte> JpegInto(SKBitmap frame, int quality)
    {
        var bytes = ToJpeg(frame, quality);
        return new ArraySegment<byte>(bytes);
    }

    public SKBitmap Rotate(SKBitmap frame, int rotation)
    {
        rotation = ((rotation % 360) + 360) % 360;
        if (rotation == 0) return frame;
        bool swap = rotation is 90 or 270;
        int w = swap ? frame.Height : frame.Width;
        int h = swap ? frame.Width : frame.Height;
        if (_rotBuf == null || _rotBuf.Width != w || _rotBuf.Height != h)
        {
            _rotBuf?.Dispose();
            _rotBuf = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        }
        using var canvas = new SKCanvas(_rotBuf);
        canvas.Clear(SKColors.Black);
        canvas.Translate(w / 2f, h / 2f);
        canvas.RotateDegrees(rotation);
        canvas.Translate(-frame.Width / 2f, -frame.Height / 2f);
        canvas.DrawBitmap(frame, 0, 0);
        return _rotBuf;
    }

    public ArraySegment<byte> BgraInto(SKBitmap frame, int rotation)
    {
        var src = Rotate(frame, rotation);
        var span = src.GetPixelSpan();
        int n = span.Length;
        if (_out.Length < n) _out = new byte[n];
        span.CopyTo(_out);
        for (int i = 3; i < n; i += 4) _out[i] = 255;
        return new ArraySegment<byte>(_out, 0, n);
    }

    public ArraySegment<byte> Rgb565Into(SKBitmap frame)
    {
        var span = frame.GetPixelSpan();
        int n = span.Length, len = n / 2;
        if (_out.Length < len) _out = new byte[len];
        for (int i = 0, j = 0; i < n; i += 4, j += 2)
        {
            int b = span[i], g = span[i + 1], r = span[i + 2];
            int v = ((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3);
            _out[j] = (byte)v;
            _out[j + 1] = (byte)(v >> 8);
        }
        return new ArraySegment<byte>(_out, 0, len);
    }
}
