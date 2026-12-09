using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace ThgOptimization.Infrastructure;

/// <summary>O instalador não pôde ser executado. Locked: nem deu para travar o arquivo (ele não foi conferido nem apagado).</summary>
internal sealed class LaunchRefusedException(string message, bool locked, Exception? inner = null) : Exception(message, inner)
{
    public bool Locked { get; } = locked;
}

/// <summary>
/// Conferir e executar como uma coisa só. O arquivo é aberto compartilhando apenas leitura (sem escrita, sem exclusão e,
/// por consequência, sem renomear), conferido pelo handle travado (caminho canônico via GetFinalPathNameByHandleW) e
/// iniciado com essa trava ainda aberta. Erros transitórios de rede/CRL (Unverifiable) recusam execução sem apagar o arquivo.
/// </summary>
internal static partial class VerifiedLaunch
{
    public static T Run<T>(string file, Action<FileStream> verify, Func<T> start, bool deleteRefused = true)
    {
        FileStream hold;
        try { hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LaunchRefusedException("Não foi possível travar o instalador para a conferência (outro programa está usando o arquivo, " +
                                             "ou ele não existe mais). Ele não foi executado.", locked: true, ex);
        }
        Exception? refusal;
        using (hold)
        {
            try { verify(hold); refusal = null; }
            catch (Exception ex) { refusal = ex; }
            if (refusal == null) return start();
        }
        bool transient = refusal is UnverifiableSignatureException;
        if (deleteRefused && !transient)
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("instalador", ex); }
        }
        throw new LaunchRefusedException(refusal.Message, locked: transient, refusal);
    }

    public static async Task<T> RunAsync<T>(string file, Func<FileStream, Task> verifyAsync, Func<Task<T>> startAsync, bool deleteRefused = true)
    {
        FileStream hold;
        try { hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LaunchRefusedException("Não foi possível travar o instalador para a conferência (outro programa está usando o arquivo, " +
                                             "ou ele não existe mais). Ele não foi executado.", locked: true, ex);
        }
        Exception? refusal;
        await using (hold)
        {
            try { await verifyAsync(hold).ConfigureAwait(false); refusal = null; }
            catch (Exception ex) { refusal = ex; }
            if (refusal == null) return await startAsync().ConfigureAwait(false);
        }
        bool transient = refusal is UnverifiableSignatureException;
        if (deleteRefused && !transient)
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("instalador", ex); }
        }
        throw new LaunchRefusedException(refusal.Message, locked: transient, refusal);
    }

    /// <summary>Caminho canônico do arquivo ligado diretamente ao handle aberto (resiste a hardlinks/junctions).</summary>
    public static string CanonicalPath(SafeFileHandle handle, string fallbackPath)
    {
        Span<char> buf = stackalloc char[512];
        uint len = GetFinalPathNameByHandleW(handle, buf, (uint)buf.Length, 0);
        if (len > 0 && len < buf.Length)
        {
            var span = buf[..(int)len];
            if (span.StartsWith(@"\\?\UNC\")) return @"\\" + span[8..].ToString();
            if (span.StartsWith(@"\\?\")) return span[4..].ToString();
            return span.ToString();
        }
        return fallbackPath;
    }

    /// <summary>SHA-256 lido pela própria trava, comparado com o esperado (hex, sem diferenciar maiúsculas).</summary>
    public static void CheckSha256(FileStream hold, string expected, string mismatch)
    {
        hold.Position = 0;
        if (!Convert.ToHexString(SHA256.HashData(hold)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(mismatch);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle hFile, Span<char> lpszFilePath, uint cchFilePath, uint dwFlags);
}
