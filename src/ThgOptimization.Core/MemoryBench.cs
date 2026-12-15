using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace ThgOptimization;

public sealed record LoadResult(double SeqReadMBs, double SmallFilesMBs, double FilesPerSec, double MapLoadSeconds, string Drive);

/// <summary>
/// Testes do que pesa em jogos fora da CPU/GPU: latência e banda da RAM, e velocidade de "carregamento de mapa"
/// (um pacote grande + muitos arquivos pequenos), lendo do disco sem o cache do Windows.
/// </summary>
public static class MemoryBench
{
    private const long LatencyBytes = 256L << 20;     // 256 MB: bem maior que qualquer cache L3
    private const long BandwidthBytes = 1L << 30;     // 1 GB
    private const long PackBytes = 512L << 20;        // "pacote" do mapa
    private const int AssetCount = 1000, AssetBytes = 64 << 10;
    private const int FILE_FLAG_NO_BUFFERING = 0x20000000;

    // ------------------------------------------------------------------ RAM

    /// <summary>
    /// Latência: percorre uma lista encadeada em ordem aleatória (permutação de Sattolo = um único ciclo).
    /// Cada leitura depende da anterior, então o processador não consegue adiantar: mede o tempo de ida à RAM.
    /// </summary>
    public static unsafe double MeasureLatencyNs(CancellationToken ct)
    {
        // Memória do Windows (fora do .NET): liberada assim que o teste acaba.
        using var mem = NativeBuffer.TryAlloc(LatencyBytes) ?? throw new OutOfMemoryException("Sem memória livre para o teste de latência.");
        long* next = mem.Longs;
        int n = (int)(LatencyBytes / sizeof(long));
        // Saltos de 64 bytes (linhas de cache diferentes) em ordem aleatória determinística.
        int lines = n / 8;
        var order = new int[lines];
        for (int i = 0; i < lines; i++) order[i] = i;
        var rng = new Random(42);
        for (int i = lines - 1; i > 0; i--) { int j = rng.Next(i); (order[i], order[j]) = (order[j], order[i]); }
        for (int i = 0; i < lines; i++) next[order[i] * 8] = order[(i + 1) % lines] * 8;
        order = null!;

        long p = 0;
        for (int i = 0; i < 200_000; i++) p = next[p]; // aquece TLB/páginas
        const int steps = 20_000_000;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < steps; i++)
        {
            p = next[p];
            if ((i & 0xFFFFF) == 0 && ct.IsCancellationRequested) break;
        }
        double ns = sw.Elapsed.TotalMilliseconds * 1e6 / steps;
        GC.KeepAlive(p);
        return ns;
    }

    /// <summary>Banda de leitura (soma) e de cópia com todas as threads, em GB/s (melhor de 3).</summary>
    public static unsafe (double Read, double Copy) MeasureBandwidth(CancellationToken ct)
    {
        int threads = Environment.ProcessorCount;
        long n = BandwidthBytes / sizeof(long);
        using var srcBuf = NativeBuffer.TryAlloc(BandwidthBytes) ?? throw new OutOfMemoryException("Sem memória livre para o teste de banda.");
        using var dstBuf = NativeBuffer.TryAlloc(BandwidthBytes) ?? throw new OutOfMemoryException("Sem memória livre para o teste de banda.");
        long* src = srcBuf.Longs, dst = dstBuf.Longs;
        long per = n / threads;
        Parallel.For(0, threads, t => { long* s = src + t * per; for (long i = 0; i < per; i++) s[i] = t + 1; });

        double bestRead = 0, bestCopy = 0;
        for (int rep = 0; rep < 3 && !ct.IsCancellationRequested; rep++)
        {
            var sw = Stopwatch.StartNew();
            long total = 0;
            Parallel.For(0, threads, () => 0L, (t, _, acc) =>
            {
                long* span = src + t * per;
                long i = 0;
                if (Vector256.IsHardwareAccelerated && per >= 16)
                {
                    var v0 = Vector256<long>.Zero;
                    var v1 = Vector256<long>.Zero;
                    var v2 = Vector256<long>.Zero;
                    var v3 = Vector256<long>.Zero;
                    for (; i + 15 < per; i += 16)
                    {
                        v0 += Vector256.Load(span + i);
                        v1 += Vector256.Load(span + i + 4);
                        v2 += Vector256.Load(span + i + 8);
                        v3 += Vector256.Load(span + i + 12);
                    }
                    acc += Vector256.Sum((v0 + v1) + (v2 + v3));
                }
                long s0 = 0, s1 = 0, s2 = 0, s3 = 0;
                for (; i + 3 < per; i += 4) { s0 += span[i]; s1 += span[i + 1]; s2 += span[i + 2]; s3 += span[i + 3]; }
                for (; i < per; i++) s0 += span[i];
                return acc + s0 + s1 + s2 + s3;
            }, acc => Interlocked.Add(ref total, acc));
            bestRead = Math.Max(bestRead, BandwidthBytes / sw.Elapsed.TotalSeconds / 1e9);

            sw.Restart();
            Parallel.For(0, threads, t =>
            {
                Buffer.MemoryCopy(src + t * per, dst + t * per, per * sizeof(long), per * sizeof(long));
            });
            // Cópia lê e escreve: conta os dois sentidos, como os benchmarks de memória fazem.
            bestCopy = Math.Max(bestCopy, 2.0 * BandwidthBytes / sw.Elapsed.TotalSeconds / 1e9);
        }
        return (bestRead, bestCopy);
    }

    // ------------------------------------------------------------------ disco

    /// <summary>
    /// Cria os arquivos de teste numa pasta temporária, lê sem cache e apaga tudo no final.
    /// progress recebe (fase, fração).
    /// </summary>
    public static LoadResult MeasureLoading(Action<string, double> progress, CancellationToken ct)
    {
        string dir = Path.Combine(Path.GetTempPath(), "tHgOptimizationBench");
        string drive = Path.GetPathRoot(dir) ?? "";
        try
        {
            Directory.CreateDirectory(dir);
            string pack = Path.Combine(dir, "mapa.pak");

            // 1) Preparação (escrita) — não entra na nota.
            var block = new byte[4 << 20];
            new Random(7).NextBytes(block); // dados incompressíveis
            using (var fs = new FileStream(pack, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.WriteThrough))
                for (long w = 0; w < PackBytes && !ct.IsCancellationRequested; w += block.Length)
                {
                    fs.Write(block);
                    progress("Preparando arquivos de teste", w / (double)(PackBytes + (long)AssetCount * AssetBytes));
                }
            for (int i = 0; i < AssetCount && !ct.IsCancellationRequested; i++)
            {
                File.WriteAllBytes(Path.Combine(dir, $"asset{i:D4}.dat"), block.AsSpan(0, AssetBytes).ToArray());
                if (i % 50 == 0) progress("Preparando arquivos de teste", (PackBytes + (double)i * AssetBytes) / (PackBytes + (long)AssetCount * AssetBytes));
            }
            ct.ThrowIfCancellationRequested();

            // 2) Leitura sequencial do pacote, sem cache (FILE_FLAG_NO_BUFFERING exige buffer alinhado).
            const int chunk = 4 << 20;
            double seqMBs, smallMBs, filesPerSec;
            unsafe
            {
                void* mem = NativeMemory.AlignedAlloc(chunk, 4096);
                try
                {
                    var buf = new Span<byte>(mem, chunk);
                    var sw = Stopwatch.StartNew();
                    using (var h = File.OpenHandle(pack, FileMode.Open, FileAccess.Read, FileShare.Read, (FileOptions)FILE_FLAG_NO_BUFFERING))
                        for (long off = 0; off < PackBytes && !ct.IsCancellationRequested; off += chunk)
                        {
                            RandomAccess.Read(h, buf, off);
                            progress("Lendo pacote do mapa", off / (double)PackBytes);
                        }
                    seqMBs = PackBytes / 1048576.0 / sw.Elapsed.TotalSeconds;

                    // 3) Muitos arquivos pequenos (texturas, sons, scripts): abrir + ler + fechar, com 8 threads
                    //    como as engines modernas. Antes, uma passada não medida: o antivírus escaneia cada arquivo
                    //    novo na 1ª abertura (~30x mais lento), coisa que já aconteceu com os arquivos de um jogo instalado.
                    progress("Antivírus verificando os arquivos novos", 0);
                    ReadAssets(dir, 8, ct);
                    sw.Restart();
                    progress("Lendo assets pequenos (8 threads)", 0.5);
                    ReadAssets(dir, 8, ct);
                    double secs = sw.Elapsed.TotalSeconds;
                    double mapSeconds = PackBytes / 1048576.0 / seqMBs + secs;
                    smallMBs = (double)AssetCount * AssetBytes / 1048576.0 / secs;
                    filesPerSec = AssetCount / secs;
                    ct.ThrowIfCancellationRequested();
                    return new LoadResult(seqMBs, smallMBs, filesPerSec, mapSeconds, drive);
                }
                finally { NativeMemory.AlignedFree(mem); }
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* limpeza de melhor esforço: o arquivo ou pasta pode já ter sumido */ }
        }
    }

    private static unsafe void ReadAssets(string dir, int threads, CancellationToken ct)
    {
        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, t =>
        {
            void* mem = NativeMemory.AlignedAlloc(AssetBytes, 4096);
            try
            {
                var buf = new Span<byte>(mem, AssetBytes);
                for (int i = t; i < AssetCount && !ct.IsCancellationRequested; i += threads)
                {
                    using var h = File.OpenHandle(Path.Combine(dir, $"asset{i:D4}.dat"), FileMode.Open, FileAccess.Read,
                                                  FileShare.Read, (FileOptions)FILE_FLAG_NO_BUFFERING);
                    RandomAccess.Read(h, buf, 0);
                }
            }
            finally { NativeMemory.AlignedFree(mem); }
        });
    }
}
