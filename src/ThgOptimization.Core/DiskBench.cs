using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using ThgOptimization.Infrastructure;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;

namespace ThgOptimization;

public sealed record DiskBenchResult(string Drive, long FileMb, double SeqReadMBs, double SeqWriteMBs,
                                     double ReadIopsQ1, double WriteIopsQ1, double ReadLatencyUs, double WriteLatencyUs,
                                     double ReadIopsQ8)
{
    /// <summary>Nota só para a barra do histórico: sequencial pesa em cópia/carregamento, 4K em abrir programas e sistema.</summary>
    public double Score => (SeqReadMBs + SeqWriteMBs) / 2 + (ReadIopsQ1 + WriteIopsQ1) / 200.0 + ReadIopsQ8 / 2000.0;
}

/// <summary>
/// Benchmark de armazenamento no estilo CrystalDiskMark: leitura e escrita sequenciais (blocos de 1 MB) e acesso
/// aleatório de 4 KB (1 e 8 requisições em paralelo). Usa FILE_FLAG_NO_BUFFERING + WRITE_THROUGH para medir o disco
/// e não o cache do Windows. O arquivo de teste é criado numa pasta própria da unidade e apagado no final.
/// </summary>
public static class DiskBench
{
    private const int FILE_FLAG_NO_BUFFERING = 0x20000000;
    private const uint FILE_LIST_DIRECTORY = 0x0001, FILE_READ_ATTRIBUTES = 0x0080, SYNCHRONIZE = 0x00100000;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
    private const int Block = 1 << 20;     // 1 MB (sequencial)
    private const int Small = 4096;        // 4 KB (aleatório)
    private const double RandomSeconds = 4;
    private static readonly TimeSpan MaxBenchDuration = TimeSpan.FromMinutes(10);

    /// <summary>Unidades que podem ser testadas (fixas e removíveis, prontas e com pelo menos 1,5 GB livres).</summary>
    public static List<(string Root, string Text)> Drives()
    {
        var list = new List<(string, string)>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable)) continue;
                if (d.TotalFreeSpace < 1536L << 20) continue;
                string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "" : $" {d.VolumeLabel}";
                list.Add((d.Name, $"{d.Name.TrimEnd('\\')}{label}"));
            }
            catch (Exception swallowed) { Infrastructure.AppLog.Debug("diskbench", swallowed); }
        }
        return list;
    }

    public static unsafe DiskBenchResult Run(string driveRoot, long fileMb, Action<string, double> progress, CancellationToken ct)
    {
        using var hardTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        hardTimeoutCts.CancelAfter(MaxBenchDuration);
        ct = hardTimeoutCts.Token;

        long fileBytes = fileMb << 20;
        var di = new DriveInfo(driveRoot);
        if (di.TotalFreeSpace < fileBytes + (512L << 20))
            throw new IOException($"Pouco espaço livre em {driveRoot} (precisa de {fileMb + 512} MB).");

        string dir = Path.Combine(driveRoot, "tHgOptimizationBench");
        string path = Path.Combine(dir, "bench.tmp");
        var (dirLock, h, expectedFinal) = OpenVerifiedBenchFile(
            dir,
            "bench.tmp",
            fileBytes,
            FileOptions.WriteThrough | FileOptions.Asynchronous | (FileOptions)FILE_FLAG_NO_BUFFERING);

        void* seqMem = NativeMemory.AlignedAlloc((nuint)Block, 4096);
        try
        {
            using (dirLock)
            using (h)
            {
                var seq = new Span<byte>(seqMem, Block);
                new Random(42).NextBytes(seq); // dados incompressíveis (não deixam o controlador "trapacear")

                // ---------- Sequencial: escrita ----------
                var sw = Stopwatch.StartNew();
                for (long off = 0; off < fileBytes; off += Block)
                {
                    ct.ThrowIfCancellationRequested();
                    RandomAccess.Write(h, seq, off);
                    progress("Escrita sequencial (1 MB)", 0.00 + 0.25 * off / fileBytes);
                }
                double seqWrite = fileMb / sw.Elapsed.TotalSeconds;

                // ---------- Sequencial: leitura ----------
                sw.Restart();
                for (long off = 0; off < fileBytes; off += Block)
                {
                    ct.ThrowIfCancellationRequested();
                    RandomAccess.Read(h, seq, off);
                    progress("Leitura sequencial (1 MB)", 0.25 + 0.25 * off / fileBytes);
                }
                double seqRead = fileMb / sw.Elapsed.TotalSeconds;

                long slots = fileBytes / Small;

                // ---------- 4 KB aleatório, 1 requisição por vez: leitura ----------
                var small = new Span<byte>(seqMem, Small);
                double readIops = RandomLoop(h, small, slots, write: false, progress, "Leitura 4 KB aleatória (1 por vez)", 0.50, 0.15, ct, out double readLat);

                // ---------- 4 KB aleatório, 1 requisição por vez: escrita ----------
                double writeIops = RandomLoop(h, small, slots, write: true, progress, "Escrita 4 KB aleatória (1 por vez)", 0.65, 0.15, ct, out double writeLat);

                // ---------- 4 KB aleatório, 8 requisições em paralelo: leitura ----------
                progress("Leitura 4 KB aleatória (8 em paralelo)", 0.80);
                double q8 = ParallelRead(path, expectedFinal, slots, 8, ct, progress);

                progress("Concluído", 1.0);
                return new DiskBenchResult(driveRoot.TrimEnd('\\'), fileMb, seqRead, seqWrite, readIops, writeIops, readLat, writeLat, q8);
            }
        }
        finally
        {
            NativeMemory.AlignedFree(seqMem);
            try { if (!DduCleaner.PassesThroughReparse(path)) File.Delete(path); } catch { /* limpeza de melhor esforço: o arquivo temporário pode já ter sumido */ }
            try { if (!DduCleaner.PassesThroughReparse(dir)) Directory.Delete(dir); } catch { /* limpeza de melhor esforço: a pasta temporária pode já ter sumido */ }
        }
    }

    internal static unsafe (SafeFileHandle DirLock, SafeFileHandle FileHandle, string ExpectedFinalPath) OpenVerifiedBenchFile(
        string dir,
        string fileName,
        long preallocationBytes,
        FileOptions options)
    {
        if ((Directory.Exists(dir) || File.Exists(dir)) && DduCleaner.PassesThroughReparse(dir))
            throw new UnauthorizedAccessException($"A pasta de benchmark {dir} atravessa um atalho/reparse point e foi recusada.");
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dir));
        if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent) && DduCleaner.PassesThroughReparse(parent))
            throw new UnauthorizedAccessException($"O caminho da pasta de benchmark {dir} atravessa um atalho/reparse point e foi recusada.");

        Directory.CreateDirectory(dir);

        // Trava a pasta sem FILE_SHARE_DELETE para impedir troca por junção entre a checagem e a abertura do bench.tmp.
        SafeFileHandle dirLock = PInvoke.CreateFile(
            dir,
            FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES | SYNCHRONIZE,
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE,
            null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OPEN_REPARSE_POINT,
            null);
        if (dirLock.IsInvalid)
        {
            dirLock.Dispose();
            throw new UnauthorizedAccessException($"Não foi possível abrir a pasta de benchmark {dir} com segurança.");
        }

        try
        {
            uint* buf = stackalloc uint[2];
            if (!PInvoke.GetFileInformationByHandleEx(dirLock, FILE_INFO_BY_HANDLE_CLASS.FileAttributeTagInfo, new Span<byte>(buf, 8)))
                throw new UnauthorizedAccessException($"Não foi possível ler os atributos da pasta de benchmark {dir}.");
            if ((buf[0] & FILE_ATTRIBUTE_REPARSE_POINT) != 0 || (buf[0] & FILE_ATTRIBUTE_DIRECTORY) == 0)
                throw new UnauthorizedAccessException($"A pasta de benchmark {dir} é um atalho/reparse point e foi recusada.");

            string? dirFinal = SafeDelete.FinalPath(dirLock);
            if (dirFinal == null)
                throw new UnauthorizedAccessException($"Não foi possível confirmar o caminho final da pasta de benchmark {dir}.");

            string path = Path.Combine(dir, fileName);
            if (File.Exists(path) && new FileInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new UnauthorizedAccessException($"O arquivo de benchmark {path} é um atalho/reparse point e foi recusado.");

            string expectedFinal = Path.Combine(dirFinal, fileName);
            SafeFileHandle h = File.OpenHandle(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite, options, preallocationBytes);
            try
            {
                if (!VerifyHandleMatchesExpectedPath(h, expectedFinal))
                    throw new UnauthorizedAccessException($"O arquivo de benchmark aberto não corresponde ao caminho esperado ({expectedFinal}).");
                return (dirLock, h, expectedFinal);
            }
            catch
            {
                h.Dispose();
                throw;
            }
        }
        catch
        {
            dirLock.Dispose();
            throw;
        }
    }

    internal static bool VerifyHandleMatchesExpectedPath(SafeFileHandle handle, string expectedFinalPath)
    {
        string? actualFinal = SafeDelete.FinalPath(handle);
        return actualFinal != null && string.Equals(actualFinal, expectedFinalPath, StringComparison.OrdinalIgnoreCase);
    }

    private static double RandomLoop(Microsoft.Win32.SafeHandles.SafeFileHandle h, Span<byte> buf, long slots, bool write,
                                     Action<string, double> progress, string phase, double start, double span,
                                     CancellationToken ct, out double latencyUs)
    {
        var rng = new Random(write ? 7 : 3);
        long ops = 0;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < RandomSeconds)
        {
            // checa o cancelamento a cada 64 operações (barato) e atualiza a barra
            for (int i = 0; i < 64; i++)
            {
                long off = rng.NextInt64(slots) * Small;
                if (write) RandomAccess.Write(h, buf, off); else RandomAccess.Read(h, buf, off);
                ops++;
            }
            ct.ThrowIfCancellationRequested();
            progress(phase, start + span * Math.Min(1, sw.Elapsed.TotalSeconds / RandomSeconds));
        }
        double secs = sw.Elapsed.TotalSeconds;
        latencyUs = secs / ops * 1e6;
        return ops / secs;
    }

    private static unsafe double ParallelRead(string path, string expectedFinalPath, long slots, int threads,
                                              CancellationToken ct, Action<string, double> progress)
    {
        long total = 0;
        var sw = Stopwatch.StartNew();
        var tasks = new Task[threads];
        for (int t = 0; t < threads; t++)
        {
            int seed = 100 + t;
            tasks[t] = Task.Factory.StartNew(() =>
            {
                using var th = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                                               FileOptions.Asynchronous | (FileOptions)FILE_FLAG_NO_BUFFERING);
                if (!VerifyHandleMatchesExpectedPath(th, expectedFinalPath))
                    throw new UnauthorizedAccessException("O arquivo de benchmark aberto em paralelo não corresponde ao caminho esperado.");
                void* mem = NativeMemory.AlignedAlloc((nuint)Small, 4096);
                try
                {
                    var buf = new Span<byte>(mem, Small);
                    var rng = new Random(seed);
                    long local = 0;
                    while (sw.Elapsed.TotalSeconds < RandomSeconds && !ct.IsCancellationRequested)
                    {
                        for (int i = 0; i < 32; i++)
                        {
                            RandomAccess.Read(th, buf, rng.NextInt64(slots) * Small);
                            local++;
                        }
                    }
                    Interlocked.Add(ref total, local);
                }
                finally { NativeMemory.AlignedFree(mem); }
            }, TaskCreationOptions.LongRunning);
        }
        try
        {
            while (!Task.WaitAll(tasks, 150))
                progress("Leitura 4 KB aleatória (8 em paralelo)", 0.80 + 0.19 * Math.Min(1, sw.Elapsed.TotalSeconds / RandomSeconds));
        }
        finally
        {
            // Quem chama fecha o handle ao sair: nenhuma thread pode continuar lendo por ele, mesmo se o progress lançar exceção.
            try { Task.WaitAll(tasks); } catch { /* as falhas de cada tarefa já são tratadas dentro dela */ }
        }
        ct.ThrowIfCancellationRequested();
        return total / sw.Elapsed.TotalSeconds;
    }
}
