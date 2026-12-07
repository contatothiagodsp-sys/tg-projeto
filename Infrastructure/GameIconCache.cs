using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Extrai e guarda em cache o ícone congelado de executáveis de jogos para exibição rápida na lista de perfis,
/// sem reabrir arquivos repetidamente e sem vazar alças GDI.
/// </summary>
public static class GameIconCache
{
    public const int MaxEntries = 256;
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<string> Order = new();
    private static readonly object EvictGate = new();

    public static int Count => Cache.Count;

    public static ImageSource? Get(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        if (Cache.TryGetValue(exePath, out var existing)) return existing;
        var extracted = Extract(exePath);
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

    private static ImageSource? Extract(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var large = new IntPtr[1];
            var small = new IntPtr[1];
            uint count = ExtractIconEx(path, 0, large, small, 1);
            if (count == 0) return null;
            IntPtr hIcon = small[0] != IntPtr.Zero ? small[0] : large[0];
            try
            {
                if (hIcon == IntPtr.Zero) return null;
                var bmp = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(24, 24));
                bmp.Freeze();
                return bmp;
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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, IntPtr[] phiconLarge, IntPtr[] phiconSmall, uint nIcons);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
