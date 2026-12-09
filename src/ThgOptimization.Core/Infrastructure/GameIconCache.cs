using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using SkiaSharp;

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

    private static byte[]? ExtractPng(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var large = new IntPtr[1];
            var small = new IntPtr[1];
            uint count = ExtractIconEx(path, 0, large, small, 1);
            if (count == 0 || count == uint.MaxValue) return null;
            IntPtr hIcon = large[0] != IntPtr.Zero ? large[0] : small[0];
            try
            {
                if (hIcon == IntPtr.Zero) return null;
                return IconToPng(hIcon);
            }
            finally
            {
                if (large[0] != IntPtr.Zero) DestroyIcon(large[0]);
                if (small[0] != IntPtr.Zero) DestroyIcon(small[0]);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or NotSupportedException)
        {
            return null;
        }
    }

    private static unsafe byte[]? IconToPng(IntPtr hIcon)
    {
        if (!GetIconInfo(hIcon, out var info)) return null;
        try
        {
            IntPtr hbm = info.hbmColor != IntPtr.Zero ? info.hbmColor : info.hbmMask;
            if (hbm == IntPtr.Zero || GetObject(hbm, sizeof(BITMAP), out var bmp) == 0) return null;
            int w = bmp.bmWidth;
            int h = info.hbmColor != IntPtr.Zero ? Math.Abs(bmp.bmHeight) : Math.Abs(bmp.bmHeight) / 2;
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
            IntPtr hdc = GetDC(IntPtr.Zero);
            if (hdc == IntPtr.Zero) return null;
            try
            {
                fixed (byte* p = pixels)
                {
                    int rows = GetDIBits(hdc, hbm, 0, (uint)h, p, ref bi, 0 /* DIB_RGB_COLORS */);
                    if (rows == 0) return null;
                }
            }
            finally { ReleaseDC(IntPtr.Zero, hdc); }

            // Ícones antigos sem canal alfa vêm com alpha=0 em toda parte: aplica máscara AND se for o caso.
            bool anyAlpha = false;
            for (int i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0) { anyAlpha = true; break; }
            }
            if (!anyAlpha && info.hbmColor != IntPtr.Zero)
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
            if (info.hbmColor != IntPtr.Zero) DeleteObject(info.hbmColor);
            if (info.hbmMask != IntPtr.Zero) DeleteObject(info.hbmMask);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO { public bool fIcon; public int xHotspot; public int yHotspot; public IntPtr hbmMask; public IntPtr hbmColor; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP { public int bmType; public int bmWidth; public int bmHeight; public int bmWidthBytes; public ushort bmPlanes; public ushort bmBitsPixel; public IntPtr bmBits; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER { public uint biSize; public int biWidth; public int biHeight; public ushort biPlanes; public ushort biBitCount; public uint biCompression; public uint biSizeImage; public int biXPelsPerMeter; public int biYPelsPerMeter; public uint biClrUsed; public uint biClrImportant; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public uint bmiColors; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, IntPtr[] phiconLarge, IntPtr[] phiconSmall, uint nIcons);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetObject(IntPtr h, int c, out BITMAP pv);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern unsafe int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, void* lpvBits, ref BITMAPINFO lpbmi, uint usage);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool DeleteObject(IntPtr ho);
}
