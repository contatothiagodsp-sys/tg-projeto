using System.Runtime;
using System.Runtime.InteropServices;

namespace ThgOptimization;

/// <summary>
/// Bloco de memória pedido direto ao Windows (VirtualAlloc), fora do coletor de lixo do .NET. Dispose devolve na hora
/// (VirtualFree/MEM_RELEASE): ao parar um teste de RAM a memória do processo cai no mesmo instante, em vez de ficar
/// retida no heap de objetos grandes do .NET até a próxima coleta.
/// </summary>
public sealed unsafe partial class NativeBuffer : IDisposable
{
    private nint _ptr;
    public long Bytes { get; }
    public long* Longs => (long*)Volatile.Read(ref _ptr);
    public long Count => Bytes / sizeof(long);
    internal bool IsDisposed => Volatile.Read(ref _ptr) == 0;

    private NativeBuffer(void* p, long bytes) { _ptr = (nint)p; Bytes = bytes; }

    /// <summary>null se o Windows não tiver memória para o bloco.</summary>
    public static NativeBuffer? TryAlloc(long bytes)
    {
        if (bytes <= 0) return null;
        void* p = VirtualAlloc(null, (nuint)bytes, 0x1000 | 0x2000 /* COMMIT | RESERVE */, 0x04 /* READWRITE */);
        return p == null ? null : new NativeBuffer(p, bytes);
    }

    public void Dispose()
    {
        nint p = Interlocked.Exchange(ref _ptr, 0);
        if (p != 0) VirtualFree((void*)p, 0, 0x8000 /* RELEASE */);
        GC.SuppressFinalize(this);
    }

    ~NativeBuffer()
    {
        nint p = Interlocked.Exchange(ref _ptr, 0);
        if (p != 0) VirtualFree((void*)p, 0, 0x8000);
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void* VirtualAlloc(void* addr, nuint size, uint type, uint protect);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool VirtualFree(void* addr, nuint size, uint type);
}

/// <summary>
/// Compacta o heap do .NET depois de testes pesados. O working set fica com o Windows: forçar as páginas para fora faz o próximo
/// timer da janela puxá-las de volta do disco, e esses page faults aparecem como engasgo no jogo.
/// O modo Aggressive é outra coisa: devolve ao Windows só o que o coletor tem livre, e nada do que está em uso sai da RAM. Sem ele, o coletor segura uma
/// geração nova do tamanho do cache L3: num 9800X3D, com 96 MB de L3, eram 49 MB presos com o heap em 23 MB. Medido com a janela escondida: 44 MB a menos.
/// </summary>
public static class MemoryRelease
{
    public static void Trim()
    {
        try { Collect(); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { Infrastructure.AppLog.Warn("memória", ex); }
    }

    /// <summary>Uma passada basta: o modo Aggressive já compacta, inclusive os objetos grandes.</summary>
    internal static void Collect()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }
}
