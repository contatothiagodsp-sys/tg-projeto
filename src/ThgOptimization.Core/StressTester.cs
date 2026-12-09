using System.Management;
using System.Runtime.InteropServices;

namespace ThgOptimization;

/// <summary>Gera carga sintética de CPU (todos os threads) e/ou RAM (escrita + verificação), com corte térmico e duração máxima.</summary>
public sealed class StressTester : IDisposable
{
    public const double DefaultCpuTempCutoffC = 95.0;
    public const double DefaultGpuTempCutoffC = 88.0;
    public static readonly TimeSpan DefaultMaxDuration = TimeSpan.FromMinutes(30);

    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private readonly List<Thread> _threads = new();
    private long _memErrors;
    private long _memPasses;
    private volatile string? _autoStoppedReason;

    public bool Running { get { lock (_gate) return _cts != null; } }
    public string? AutoStoppedReason => _autoStoppedReason;
    public long MemoryErrors => Interlocked.Read(ref _memErrors);
    public long MemoryPasses => Interlocked.Read(ref _memPasses);
    public long MemoryAllocatedBytes { get; private set; }

    /// <param name="cpu">Carga em todos os processadores lógicos.</param>
    /// <param name="ram">Aloca uma fração da RAM livre e grava/verifica padrões continuamente.</param>
    /// <param name="ramFraction">Fração da memória livre a usar (0.1 a 0.9).</param>
    /// <param name="maxDuration">Tempo máximo de execução contínua (padrão 30 min).</param>
    /// <param name="cpuTemp">Leitor opcional da temperatura da CPU (°C) para corte de segurança a 95 °C.</param>
    /// <param name="gpuTemp">Leitor opcional da temperatura da GPU (°C) para corte de segurança a 88 °C.</param>
    public void Start(bool cpu, bool ram, double ramFraction = 0.6, TimeSpan? maxDuration = null,
                      Func<double?>? cpuTemp = null, Func<double?>? gpuTemp = null)
    {
        lock (_gate)
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Interlocked.Exchange(ref _memErrors, 0);
            Interlocked.Exchange(ref _memPasses, 0);
            _autoStoppedReason = null;
            MemoryAllocatedBytes = 0;

            int cpuThreads = Environment.ProcessorCount;
            // Com RAM ativa, reserva um thread para o worker de memória.
            if (cpu && ram && cpuThreads > 1) cpuThreads--;

            if (cpu)
                for (int i = 0; i < cpuThreads; i++)
                {
                    int seed = i;
                    StartThread(() => CpuWorker(token, seed), $"Stress CPU {seed}");
                }

            if (ram)
            {
                long bytes = (long)(FreePhysicalMemory() * Math.Clamp(ramFraction, 0.1, 0.9));
                MemoryAllocatedBytes = bytes;
                StartThread(() => RamWorker(token, bytes), "Stress RAM");
            }

            var cap = maxDuration ?? DefaultMaxDuration;
            StartThread(() => WatchdogWorker(token, cap, cpuTemp, gpuTemp), "Stress Watchdog");
        }
    }

    private void WatchdogWorker(CancellationToken token, TimeSpan cap, Func<double?>? cpuTemp, Func<double?>? gpuTemp)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!token.WaitHandle.WaitOne(500))
        {
            if (sw.Elapsed >= cap)
            {
                _autoStoppedReason = $"Tempo máximo de segurança atingido ({cap.TotalMinutes:0.#} min).";
                _ = Task.Run(Stop);
                return;
            }
            if (cpuTemp?.Invoke() is double ct && ct >= DefaultCpuTempCutoffC)
            {
                _autoStoppedReason = $"Corte térmico: CPU atingiu {ct:0.#} °C (limite {DefaultCpuTempCutoffC:0} °C).";
                _ = Task.Run(Stop);
                return;
            }
            if (gpuTemp?.Invoke() is double gt && gt >= DefaultGpuTempCutoffC)
            {
                _autoStoppedReason = $"Corte térmico: GPU atingiu {gt:0.#} °C (limite {DefaultGpuTempCutoffC:0} °C).";
                _ = Task.Run(Stop);
                return;
            }
        }
    }

    public void Dispose() => Stop();

    public void Stop()
    {
        CancellationTokenSource? cts;
        Thread[] threads;
        lock (_gate)
        {
            if (_cts == null) return;
            cts = _cts;
            _cts = null;
            threads = _threads.ToArray();
            _threads.Clear();
        }
        cts.Cancel();
        // O worker de RAM confere o cancelamento a cada 1 MB: sai em milissegundos e libera os blocos no finally.
        foreach (var t in threads) t.Join(10_000);
        cts.Dispose();
        MemoryAllocatedBytes = 0;
        MemoryRelease.Trim();
    }

    private void StartThread(ThreadStart body, string name)
    {
        // BelowNormal mantém a interface responsiva sem reduzir a carga (núcleos continuam a 100%).
        var t = new Thread(body) { IsBackground = true, Name = name, Priority = ThreadPriority.BelowNormal };
        _threads.Add(t);
        t.Start();
    }

    private static void CpuWorker(CancellationToken token, int seed)
    {
        // Mistura ponto flutuante (FMA/sqrt/sin) e inteiros sobre um buffer que cabe no cache L1/L2.
        var buf = new double[4096];
        for (int i = 0; i < buf.Length; i++) buf[i] = i + seed + 1;
        ulong x = (ulong)(seed + 1) * 0x9E3779B97F4A7C15UL;

        while (!token.IsCancellationRequested)
        {
            for (int rep = 0; rep < 64; rep++)
            {
                for (int i = 0; i < buf.Length; i++)
                {
                    double v = buf[i];
                    v = Math.FusedMultiplyAdd(v, 1.0000001, 0.5);
                    v = Math.Sqrt(v * v + 1.0) + Math.Sin(v) * 1e-3;
                    buf[i] = v > 1e12 ? i + 1 : v;

                    x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                }
            }
            if (x == 0) buf[0] = 0; // evita que o JIT elimine o cálculo inteiro
        }
    }

    /// <summary>
    /// Blocos de 128 MB pedidos direto ao Windows (fora do .NET): ao parar, cada bloco é devolvido na hora. Antes eram
    /// arrays do .NET, que ficavam presos no heap de objetos grandes e mantinham o processo com GBs depois do teste.
    /// </summary>
    private unsafe void RamWorker(CancellationToken token, long totalBytes)
    {
        const long chunkBytes = 128L << 20;
        const long check = 128 * 1024; // confere o cancelamento a cada 1 MB
        var chunks = new List<NativeBuffer>();
        try
        {
            long allocated = 0;
            while (allocated + chunkBytes <= totalBytes && !token.IsCancellationRequested)
            {
                var b = NativeBuffer.TryAlloc(chunkBytes);
                if (b == null) break; // segue com o que conseguiu
                chunks.Add(b);
                allocated += chunkBytes;
            }
            MemoryAllocatedBytes = allocated;
            if (chunks.Count == 0) return;

            ulong pass = 0;
            while (!token.IsCancellationRequested)
            {
                pass++;
                long pattern = unchecked((long)(pass * 0x9E3779B97F4A7C15UL));
                foreach (var c in chunks)
                {
                    long* p = c.Longs; long n = c.Count;
                    for (long i = 0; i < n; i++)
                    {
                        p[i] = pattern ^ i;
                        if ((i & (check - 1)) == 0 && token.IsCancellationRequested) return;
                    }
                }
                foreach (var c in chunks)
                {
                    long* p = c.Longs; long n = c.Count, errs = 0;
                    for (long i = 0; i < n; i++)
                    {
                        if (p[i] != (pattern ^ i)) errs++;
                        if ((i & (check - 1)) == 0 && token.IsCancellationRequested) break;
                    }
                    if (errs > 0) Interlocked.Add(ref _memErrors, errs);
                    if (token.IsCancellationRequested) return;
                }
                Interlocked.Increment(ref _memPasses);
            }
        }
        finally
        {
            foreach (var c in chunks) c.Dispose();
            chunks.Clear();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    private static long FreePhysicalMemory()
    {
        var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref ms) && ms.ullAvailPhys > 0)
            return (long)Math.Min(ms.ullAvailPhys, (ulong)long.MaxValue);
        try
        {
            using var s = new ManagementObjectSearcher("SELECT FreePhysicalMemory FROM Win32_OperatingSystem");
            using (var results = s.Get())
            foreach (ManagementObject mo in results)
            using (mo)
                return Convert.ToInt64(mo["FreePhysicalMemory"]) * 1024; // vem em KB
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("stresstester", swallowed); }
        return 1L << 30;
    }
}
