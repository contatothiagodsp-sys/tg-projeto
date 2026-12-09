using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Apagar uma árvore de pastas sendo administrador, dentro de pastas em que um usuário comum também escreve (%TEMP%, caches
/// de shader, C:\AMD). Conferir "é junction?" e depois apagar pelo caminho deixa uma janela: entre as duas coisas, um programa
/// sem privilégio troca a subpasta por um atalho para o System32 e o administrador apaga o alvo.
///
/// Aqui nada é apagado pelo caminho. Cada item é aberto sem seguir ponto de reparse (FILE_FLAG_OPEN_REPARSE_POINT), conferido
/// pelo próprio handle (atributos e caminho final) e apagado pelo mesmo handle (FileDispositionInfoEx). Cada pasta percorrida
/// fica aberta sem FILE_SHARE_DELETE enquanto se trabalha dentro dela, então não pode ser renomeada nem trocada. E o caminho
/// final de cada item precisa ser exatamente pasta-pai + nome: se algo no caminho virou atalho, o item fica de fora.
/// </summary>
internal static partial class SafeDelete
{
    public readonly record struct Result(int Files, long Bytes, int Left);

    /// <summary>Decide, por arquivo, se ele sai: caminho exibido, tamanho e última gravação (UTC).</summary>
    public delegate bool FileFilter(string path, long size, DateTime lastWriteUtc);

    private const int MaxDepth = 256;

    /// <summary>
    /// Apaga o conteúdo de <paramref name="dir"/> e, sem <paramref name="keepRoot"/>, a própria pasta. Pontos de reparse nunca
    /// são atravessados: sem filtro, o atalho em si é removido (não o que está do outro lado); com filtro, ele fica.
    /// </summary>
    public static Result Tree(string dir, Action<string>? deleted = null, Action<string>? inUse = null, bool keepRoot = false,
                              FileFilter? filter = null)
    {
        var acc = new Accumulator(deleted, inUse);
        if (!Directory.Exists(dir) && !File.Exists(dir)) return default;

        // A raiz: com DELETE quando ela mesma sai. Se outro programa a tiver aberta sem compartilhar exclusão, segue sem DELETE
        // (o conteúdo ainda sai, a pasta fica).
        SafeFileHandle root = Open(dir, directory: true, wantDelete: !keepRoot);
        if (root.IsInvalid && !keepRoot)
        {
            root.Dispose();
            root = Open(dir, directory: true, wantDelete: false);
        }
        using (root)
        {
            if (root.IsInvalid) return default;
            if (!TryAttributes(root, out uint attrs)) return default;
            if ((attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            {
                // A raiz é um atalho: remove só o atalho (quando a pasta sai), nunca entra nele.
                if (!keepRoot && filter == null) TryDispose(root);
                return default;
            }
            if ((attrs & FILE_ATTRIBUTE_DIRECTORY) == 0) return default;
            string? rootFinal = FinalPath(root);
            if (rootFinal == null) return default;

            Walk(root, rootFinal, Path.TrimEndingDirectorySeparator(dir), filter, acc, depth: 0);

            if (!keepRoot) TryDispose(root); // só sai se ficou vazia
        }
        return new Result(acc.Files, acc.Bytes, acc.Left);
    }

    private sealed class Accumulator(Action<string>? deleted, Action<string>? inUse)
    {
        public int Files, Left;
        public long Bytes;
        public void Deleted(string p) => deleted?.Invoke(p);
        public void InUse(string p) { Left++; inUse?.Invoke(p); }
    }

    private static void Walk(SafeFileHandle dirHandle, string dirFinal, string dirShown, FileFilter? filter, Accumulator acc, int depth)
    {
        if (depth >= MaxDepth) return;
        List<(string Name, bool IsDir)> children;
        try
        {
            // Enumera pelo caminho final da pasta já travada: o nome resolvido aqui é o mesmo que foi conferido.
            children = new DirectoryInfo(dirFinal)
                .EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false })
                .Select(i => (i.Name, (i.Attributes & FileAttributes.Directory) != 0))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("exclusao", ex);
            return;
        }

        foreach (var (name, isDir) in children)
        {
            string expected = Path.Combine(dirFinal, name);
            string shown = Path.Combine(dirShown, name);
            using var h = Open(expected, isDir, wantDelete: true);
            if (h.IsInvalid) { if (!isDir) acc.InUse(shown); continue; }
            if (!TryAttributes(h, out uint attrs)) { acc.InUse(shown); continue; }

            if ((attrs & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
            {
                // Atalho (junction, symlink): nunca atravessado. Sem filtro, o próprio atalho sai; o alvo não é tocado.
                if (filter == null) TryDispose(h);
                continue;
            }

            // O item aberto precisa ser exatamente pasta + nome. Qualquer desvio (algo no caminho virou atalho entre a listagem e
            // a abertura) e ele fica de fora.
            string? final = FinalPath(h);
            if (final == null || !string.Equals(final, expected, StringComparison.OrdinalIgnoreCase))
            {
                AppLog.Warn("exclusao", $"Item fora do lugar esperado, ignorado: {shown}");
                acc.InUse(shown);
                continue;
            }

            if ((attrs & FILE_ATTRIBUTE_DIRECTORY) != 0)
            {
                Walk(h, final, shown, filter, acc, depth + 1);
                TryDispose(h); // sai só se ficou vazia
                continue;
            }

            long size = TryStandard(h, out long eof) ? eof : 0;
            if (filter != null)
            {
                DateTime lastWrite = TryLastWriteUtc(h, out var lw) ? lw : DateTime.MaxValue;
                if (!filter(shown, size, lastWrite)) continue;
            }
            if (TryDispose(h)) { acc.Files++; acc.Bytes += size; acc.Deleted(shown); }
            else acc.InUse(shown);
        }
    }

    // ------------------------------------------------------------------ Win32

    private const uint DELETE = 0x00010000, SYNCHRONIZE = 0x00100000, FILE_LIST_DIRECTORY = 0x0001, FILE_READ_ATTRIBUTES = 0x0080;
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, FILE_SHARE_DELETE = 4, OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
    private const int FileBasicInfo = 0, FileStandardInfo = 1, FileDispositionInfo = 4, FileAttributeTagInfo = 9, FileDispositionInfoEx = 21;
    private const uint FILE_DISPOSITION_FLAG_DELETE = 0x1, FILE_DISPOSITION_FLAG_POSIX_SEMANTICS = 0x2, FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE = 0x10;

    /// <summary>
    /// Pastas abrem sem FILE_SHARE_DELETE: enquanto o handle existir, ninguém renomeia nem troca a pasta. Arquivos compartilham
    /// tudo (só precisam ser apagados, e assim um leitor não impede a exclusão).
    /// </summary>
    private static SafeFileHandle Open(string path, bool directory, bool wantDelete)
    {
        uint access = FILE_READ_ATTRIBUTES | SYNCHRONIZE | (wantDelete ? DELETE : 0) | (directory ? FILE_LIST_DIRECTORY : 0);
        uint share = directory ? FILE_SHARE_READ | FILE_SHARE_WRITE : FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE;
        return CreateFileW(path, access, share, IntPtr.Zero, OPEN_EXISTING,
                           FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
    }

    private static unsafe bool TryAttributes(SafeFileHandle h, out uint attributes)
    {
        uint* buf = stackalloc uint[2]; // FILE_ATTRIBUTE_TAG_INFO: FileAttributes, ReparseTag
        bool ok = GetFileInformationByHandleEx(h, FileAttributeTagInfo, buf, 8);
        attributes = ok ? buf[0] : 0;
        return ok;
    }

    private static unsafe bool TryStandard(SafeFileHandle h, out long endOfFile)
    {
        long* buf = stackalloc long[3]; // FILE_STANDARD_INFO: AllocationSize, EndOfFile, NumberOfLinks/DeletePending/Directory
        bool ok = GetFileInformationByHandleEx(h, FileStandardInfo, buf, 24);
        endOfFile = ok ? buf[1] : 0;
        return ok;
    }

    private static unsafe bool TryLastWriteUtc(SafeFileHandle h, out DateTime lastWriteUtc)
    {
        long* buf = stackalloc long[5]; // FILE_BASIC_INFO: Creation, LastAccess, LastWrite, Change, FileAttributes (+pad)
        bool ok = GetFileInformationByHandleEx(h, FileBasicInfo, buf, 40);
        lastWriteUtc = ok && buf[2] > 0 ? DateTime.FromFileTimeUtc(buf[2]) : DateTime.MaxValue;
        return ok;
    }

    /// <summary>Apaga pelo handle. Pasta só sai vazia. Windows sem FileDispositionInfoEx (antes do 10 1809): exclusão clássica.</summary>
    private static unsafe bool TryDispose(SafeFileHandle h)
    {
        uint flags = FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_POSIX_SEMANTICS | FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE;
        if (SetFileInformationByHandle(h, FileDispositionInfoEx, &flags, sizeof(uint))) return true;
        int err = Marshal.GetLastPInvokeError();
        if (err is not (87 or 50 or 1)) return false; // ERROR_INVALID_PARAMETER / NOT_SUPPORTED / INVALID_FUNCTION: sem a versão Ex
        byte delete = 1;
        return SetFileInformationByHandle(h, FileDispositionInfo, &delete, 1);
    }

    internal static unsafe string? FinalPath(SafeFileHandle h)
    {
        const uint FILE_NAME_NORMALIZED = 0, VOLUME_NAME_DOS = 0;
        char* small = stackalloc char[512];
        uint n = GetFinalPathNameByHandleW(h, small, 512, FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
        if (n == 0) return null;
        if (n < 512) return new string(small, 0, (int)n);
        var big = new char[n + 1];
        fixed (char* p = big)
        {
            uint m = GetFinalPathNameByHandleW(h, p, (uint)big.Length, FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
            return m == 0 || m >= big.Length ? null : new string(p, 0, (int)m);
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle h, int infoClass, void* info, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetFileInformationByHandle(SafeFileHandle h, int infoClass, void* info, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial uint GetFinalPathNameByHandleW(SafeFileHandle h, char* buffer, uint size, uint flags);
}
