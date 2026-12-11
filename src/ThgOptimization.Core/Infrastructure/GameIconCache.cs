using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using SkiaSharp;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Extrai e guarda em cache os bytes PNG (32×32) do ícone de executáveis de jogos para exibição rápida na lista de perfis,
/// sem reabrir arquivos repetidamente e sem depender de WPF nem vazar alças GDI.
/// </summary>
public static partial class GameIconCache
{
    public const int MaxEntries = 256;
    private static readonly ConcurrentDictionary<string, byte[]?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<string> Order = new();
    private static readonly Lock EvictGate = new();

    public static int Count => Cache.Count;

    public static byte[]? GetPng(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        if (Cache.TryGetValue(exePath, out var existing)) return existing;
        var extracted = ExtractPng(exePath);
        if (extracted == null) return null; // não memoriza falha transitória para sempre
        lock (EvictGate)
        {
            if (Cache.TryAdd(exePath, extracted))
            {
                Order.Enqueue(exePath);
                while (Cache.Count > MaxEntries && Order.TryDequeue(out var oldest))
                    Cache.TryRemove(oldest, out _);
            }
            return Cache.TryGetValue(exePath, out var cur) ? cur : extracted;
        }
    }

    public static void Clear()
    {
        lock (EvictGate)
        {
            Cache.Clear();
            while (Order.TryDequeue(out _)) { }
        }
    }

    private static unsafe byte[]? ExtractPng(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            Span<HICON> large = stackalloc HICON[1];
            Span<HICON> small = stackalloc HICON[1];
            uint count = PInvoke.ExtractIconEx(path, 0, large, small);
            if (count == 0 || count == uint.MaxValue) return null;
            HICON hIcon = !large[0].IsNull ? large[0] : small[0];
            try
            {
                if (hIcon.IsNull) return null;
                return IconToPng(hIcon);
            }
            finally
            {
                if (!large[0].IsNull) PInvoke.DestroyIcon(large[0]);
                if (!small[0].IsNull) PInvoke.DestroyIcon(small[0]);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or NotSupportedException)
        {
            return null;
        }
    }

    private static unsafe byte[]? IconToPng(HICON hIcon)
    {
        ICONINFO info;
        if (!PInvoke.GetIconInfo(hIcon, &info)) return null;
        try
        {
            HBITMAP hbm = !info.hbmColor.IsNull ? info.hbmColor : info.hbmMask;
            BITMAP bmp;
            if (hbm.IsNull || PInvoke.GetObject(new HGDIOBJ(hbm.Value), sizeof(BITMAP), &bmp) == 0) return null;
            int w = bmp.bmWidth;
            int h = !info.hbmColor.IsNull ? Math.Abs(bmp.bmHeight) : Math.Abs(bmp.bmHeight) / 2;
            if (w <= 0 || h <= 0 || w > 512 || h > 512) return null;

            var bi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)sizeof(BITMAPINFOHEADER),
                    biWidth = w,
                    biHeight = -h, // top-down BGRA
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0, // BI_RGB
                },
            };

            byte[] pixels = new byte[w * h * 4];
            HDC hdc = PInvoke.GetDC(HWND.Null);
            if (hdc.IsNull) return null;
            try
            {
                fixed (byte* p = pixels)
                {
                    int rows = PInvoke.GetDIBits(hdc, hbm, 0, (uint)h, p, &bi, DIB_USAGE.DIB_RGB_COLORS);
                    if (rows == 0) return null;
                }
            }
            finally { PInvoke.ReleaseDC(HWND.Null, hdc); }

            // Ícones antigos sem canal alfa vêm com alpha=0 em toda parte: aplica máscara AND se for o caso.
            bool anyAlpha = false;
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0) { anyAlpha = true; break; }
            }
            if (!anyAlpha && !info.hbmColor.IsNull)
            {
                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            }

            using var skBmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            Marshal.Copy(pixels, 0, skBmp.GetPixels(), pixels.Length);
            using var img = SKImage.FromBitmap(skBmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }
        finally
        {
            if (!info.hbmColor.IsNull) PInvoke.DeleteObject(new HGDIOBJ(info.hbmColor.Value));
            if (!info.hbmMask.IsNull) PInvoke.DeleteObject(new HGDIOBJ(info.hbmMask.Value));
        }
    }
}
