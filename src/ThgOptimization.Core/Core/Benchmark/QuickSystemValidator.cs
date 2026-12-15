using System.Diagnostics;
using System.Runtime.Intrinsics;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Core.Benchmark;

public sealed record QuickValidationSnapshot(
    DateTime Timestamp,
    string Label,
    bool GamerModeActive,
    double CpuResponseScore,
    double SchedulerWakeP99Us,
    double RamBandwidthGBs,
    double RamLatencyNs,
    double FreeRamMb,
    double TimerResMs,
    int? TweaksActive,
    int? TweaksTotal,
    int? TurboScore)
{
    /// <summary>Regra de percentil do jitter p99: 0 = anterior (sem campo gravado); 1 = PresentMon.</summary>
    public int PercentileRuleVersion { get; init; } = FrameStatistics.PreviousPercentileRuleVersion;
    public bool UsesPreviousPercentileRule => PercentileRuleVersion < FrameStatistics.CurrentPercentileRuleVersion;
}

public enum QuickValidationMetricKind
{
    Physical,
    Configuration,
    Inventory,
}

public sealed record QuickValidationDelta(
    string Metric,
    string Before,
    string After,
    string DeltaText,
    double Goodness,
    QuickValidationMetricKind Kind = QuickValidationMetricKind.Physical);

public sealed record QuickValidationComparison(
    QuickValidationSnapshot Before,
    QuickValidationSnapshot After,
    List<QuickValidationDelta> Rows,
    string Headline,
    string Summary);

/// <summary>
/// Validador rápido (~6 s) de Antes × Depois para comprovar mudanças reais do Modo Gamer / Windows no sistema:
/// resposta single-thread da CPU, jitter de agendamento (p99), banda/latência de RAM, memória livre, timer do Windows e nota TURBO.
/// </summary>
public static class QuickSystemValidator
{
    public static QuickValidationSnapshot Run(
        string label,
        bool gamerModeActive,
        int? tweaksActive,
        int? tweaksTotal,
        int? turboScore,
        Action<string>? progress,
        CancellationToken ct)
    {
        progress?.Invoke("Medindo timer do sistema e jitter de agendamento…");
        double timerResMs = NativePerfApi.QueryTimerResolutionMs() ?? 0;
        double wakeP99Us = MeasureSchedulerWakeP99Us(ct);
        ct.ThrowIfCancellationRequested();

        progress?.Invoke("Medindo resposta da CPU (single-thread)…");
        double cpuScore = MeasureCpuResponse(ct);
        ct.ThrowIfCancellationRequested();

        progress?.Invoke("Medindo latência e largura de banda da RAM (SIMD)…");
        double ramLatencyNs = MeasureQuickRamLatencyNs(ct);
        ct.ThrowIfCancellationRequested();
        double ramBwGBs = MeasureQuickRamBandwidthGBs(ct);
        ct.ThrowIfCancellationRequested();

        var (total, avail) = Optimizer.MemoryStatus();
        double freeRamMb = total > 0 ? avail / 1048576.0 : 0;

        return new QuickValidationSnapshot(
            Timestamp: DateTime.Now,
            Label: label,
            GamerModeActive: gamerModeActive,
            CpuResponseScore: Math.Round(cpuScore, 1),
            SchedulerWakeP99Us: Math.Round(wakeP99Us, 0),
            RamBandwidthGBs: Math.Round(ramBwGBs, 1),
            RamLatencyNs: Math.Round(ramLatencyNs, 1),
            FreeRamMb: Math.Round(freeRamMb, 0),
            TimerResMs: Math.Round(timerResMs, 2),
            TweaksActive: tweaksActive,
            TweaksTotal: tweaksTotal,
            TurboScore: turboScore)
        {
            PercentileRuleVersion = FrameStatistics.CurrentPercentileRuleVersion,
        };
    }

    /// <summary>Compara duas medições aplicando bandas mortas realistas para separar ganho real de ruído.</summary>
    public static QuickValidationComparison Compare(QuickValidationSnapshot before, QuickValidationSnapshot after)
    {
        var rows = new List<QuickValidationDelta>();
        int improved = 0, regressed = 0;

        void AddPctMetric(string name, double b, double a, string fmt, string unit, bool higherIsBetter, double deadbandPct)
        {
            if (b <= 0 || a <= 0)
            {
                rows.Add(new QuickValidationDelta(name, b > 0 ? $"{b.ToString(fmt)}{unit}" : "—", a > 0 ? $"{a.ToString(fmt)}{unit}" : "—", "—", 0));
                return;
            }
            double pct = (a - b) / b * 100.0;
            bool neutral = Math.Abs(pct) < deadbandPct;
            double goodness = neutral ? 0 : (higherIsBetter ? pct : -pct);
            string arrow = neutral ? "≈" : pct > 0 ? "▲" : "▼";
            string delta = neutral ? $"≈ estável ({pct:+0.0;-0.0}%)" : $"{arrow} {pct:+0.0;-0.0}%";
            if (goodness > 0) improved++;
            else if (goodness < 0) regressed++;
            rows.Add(new QuickValidationDelta(name, $"{b.ToString(fmt)}{unit}", $"{a.ToString(fmt)}{unit}", delta, goodness));
        }

        void AddAbsMetric(string name, double b, double a, string fmt, string unit, bool higherIsBetter, double deadbandAbs, bool validBoth = true, bool countsAsPerformance = true, QuickValidationMetricKind kind = QuickValidationMetricKind.Physical)
        {
            if (!validBoth)
            {
                rows.Add(new QuickValidationDelta(name, "—", "—", "—", 0, kind));
                return;
            }
            double diff = a - b;
            bool neutral = Math.Abs(diff) < deadbandAbs;
            double goodness = neutral ? 0 : (higherIsBetter ? diff : -diff);
            string arrow = neutral ? "≈" : diff > 0 ? "▲" : "▼";
            string delta = neutral ? "≈ sem mudança" : $"{arrow} {diff.ToString("+" + fmt + ";-" + fmt)}{unit}";
            if (countsAsPerformance)
            {
                if (goodness > 0) improved++;
                else if (goodness < 0) regressed++;
            }
            rows.Add(new QuickValidationDelta(name, $"{b.ToString(fmt)}{unit}", $"{a.ToString(fmt)}{unit}", delta, goodness, kind));
        }

        AddPctMetric("Resposta CPU (1T)", before.CpuResponseScore, after.CpuResponseScore, "N0", " pts", higherIsBetter: true, deadbandPct: 1.5);
        AddPctMetric("Jitter agendador (p99)", before.SchedulerWakeP99Us, after.SchedulerWakeP99Us, "N0", " µs", higherIsBetter: false, deadbandPct: 3.0);
        AddPctMetric("Banda de RAM (SIMD)", before.RamBandwidthGBs, after.RamBandwidthGBs, "0.0", " GB/s", higherIsBetter: true, deadbandPct: 1.5);
        AddPctMetric("Latência de RAM", before.RamLatencyNs, after.RamLatencyNs, "0.0", " ns", higherIsBetter: false, deadbandPct: 2.0);
        AddAbsMetric("RAM livre", before.FreeRamMb, after.FreeRamMb, "N0", " MB", higherIsBetter: true, deadbandAbs: 50, validBoth: before.FreeRamMb > 0 && after.FreeRamMb > 0);
        AddAbsMetric("Timer do Windows", before.TimerResMs, after.TimerResMs, "0.00", " ms", higherIsBetter: false, deadbandAbs: 0.05, validBoth: before.TimerResMs > 0 && after.TimerResMs > 0);

        static string FormatTweaks(QuickValidationSnapshot s) =>
            s.TweaksActive is { } active
                ? s.TweaksTotal is { } total ? $"{active}/{total}" : $"{active}"
                : s.TweaksTotal is { } totalOnly ? $"—/{totalOnly}" : "—";

        string twDeltaText = before.TweaksActive is { } bActive && after.TweaksActive is { } aActive
            ? (aActive - bActive) switch
            {
                0 => "≈ igual (inventário)",
                > 0 => $"+{aActive - bActive} ativo(s) (inventário)",
                _ => $"{aActive - bActive} ativo(s) (inventário)",
            }
            : "—";
        rows.Add(new QuickValidationDelta(
            "Ajustes Windows",
            FormatTweaks(before),
            FormatTweaks(after),
            twDeltaText,
            0,
            QuickValidationMetricKind.Inventory));

        if (before.TurboScore.HasValue || after.TurboScore.HasValue)
        {
            if (before.TurboScore is { } bScore && after.TurboScore is { } aScore)
                AddAbsMetric("Nota TURBO", bScore, aScore, "0", " pts", higherIsBetter: true, deadbandAbs: 1,
                    countsAsPerformance: false, kind: QuickValidationMetricKind.Configuration);
            else
                rows.Add(new QuickValidationDelta(
                    "Nota TURBO",
                    before.TurboScore is { } bOnly ? $"{bOnly} pts" : "—",
                    after.TurboScore is { } aOnly ? $"{aOnly} pts" : "—",
                    "—",
                    0,
                    QuickValidationMetricKind.Configuration));
        }

        string headline = improved > 0 && regressed == 0
            ? $"Ganho real detectado em {improved} métrica(s)"
            : improved > regressed
                ? $"Melhora líquida: {improved} ganho(s) e {regressed} variação(ões)"
                : regressed > improved
                    ? $"Atenção: {regressed} métrica(s) pioraram após a mudança"
                    : "Sem diferença medida fora da margem de ruído";

        string summary =
            $"Antes ({before.Timestamp:HH:mm:ss}) vs. Depois ({after.Timestamp:HH:mm:ss}) · " +
            (after.GamerModeActive ? "Modo Gamer ATIVO" : "Modo Gamer desligado") +
            (improved > 0 ? $" · {improved} indicador(es) melhoraram fora da banda de ruído." : " · Para FPS exato por jogo, use o Performance Lab abaixo.");

        return new QuickValidationComparison(before, after, rows, headline, summary);
    }

    private static double MeasureSchedulerWakeP99Us(CancellationToken ct)
    {
        const int Iterations = 80;
        var samples = new double[Iterations];
        int count = 0;
        double ticksToUs = 1_000_000.0 / Stopwatch.Frequency;
        var totalBudget = Stopwatch.StartNew();

        // Aquecimento curto
        Thread.Sleep(1);
        for (int i = 0; i < Iterations && !ct.IsCancellationRequested && totalBudget.ElapsedMilliseconds < 1500; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            Thread.Sleep(1);
            long t1 = Stopwatch.GetTimestamp();
            samples[count++] = (t1 - t0) * ticksToUs;
        }
        if (count == 0) return 0;
        Array.Sort(samples, 0, count);
        return P99FromSorted(samples.AsSpan(0, count));
    }

    /// <summary>P99 sobre amostras já ordenadas, pela regra compartilhada de percentil do Core. Lista vazia devolve 0.</summary>
    internal static double P99FromSorted(ReadOnlySpan<double> sorted) => FrameStatistics.Percentile(sorted, 0.99);

    private static double MeasureCpuResponse(CancellationToken ct)
    {
        const int Batch = 200_000;
        double acc = 1.0001;
        // Aquecimento
        for (int i = 0; i < 50_000; i++)
            acc = Math.Sqrt(acc + (i & 255) * 0.001) + Math.Sin(i * 0.001) * 0.0001;

        long iterations = 0;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 1100 && !ct.IsCancellationRequested)
        {
            for (int i = 0; i < Batch; i++)
            {
                double x = acc + (i & 1023) * 1e-4;
                acc = Math.Sqrt(x) + (Math.Sin(x) + Math.Cos(x)) * 0.0002;
            }
            iterations += Batch;
        }
        GC.KeepAlive(acc);
        double ms = Math.Max(1.0, sw.Elapsed.TotalMilliseconds);
        // Normalizado em operações por milissegundo (escala intuitiva em milhares)
        return iterations / ms / 100.0;
    }

    private static unsafe double MeasureQuickRamLatencyNs(CancellationToken ct)
    {
        // 64 MB cabe dentro do cache L3 de CPUs Ryzen X3D (96-128 MB); 256 MB força leitura da DRAM real.
        const long Bytes = 256L << 20;
        using var mem = NativeBuffer.TryAlloc(Bytes);
        if (mem == null) return 0;

        long* next = mem.Longs;
        int n = (int)(Bytes / sizeof(long));
        int lines = n / 8;
        var order = new int[lines];
        for (int i = 0; i < lines; i++) order[i] = i;
        var rng = new Random(42);
        for (int i = lines - 1; i > 0; i--)
        {
            int j = rng.Next(i);
            (order[i], order[j]) = (order[j], order[i]);
        }
        for (int i = 0; i < lines; i++) next[order[i] * 8] = order[(i + 1) % lines] * 8;
        order = null!;

        long p = 0;
        for (int i = 0; i < 100_000; i++) p = next[p];
        const int Steps = 4_000_000;
        var sw = Stopwatch.StartNew();
        int done = 0;
        for (; done < Steps; done++)
        {
            p = next[p];
            if ((done & 0x7FFFF) == 0 && ct.IsCancellationRequested) break;
        }
        GC.KeepAlive(p);
        return done == 0 ? 0 : sw.Elapsed.TotalMilliseconds * 1e6 / done;
    }

    private static unsafe double MeasureQuickRamBandwidthGBs(CancellationToken ct)
    {
        const long Bytes = 256L << 20;
        using var buf = NativeBuffer.TryAlloc(Bytes);
        if (buf == null) return 0;

        int threads = Math.Max(1, Environment.ProcessorCount);
        long n = Bytes / sizeof(long);
        long* src = buf.Longs;
        long per = n / threads;
        Parallel.For(0, threads, t =>
        {
            long* s = src + t * per;
            for (long i = 0; i < per; i++) s[i] = t + 1;
        });

        double best = 0;
        for (int rep = 0; rep < 2 && !ct.IsCancellationRequested; rep++)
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
                long sum = 0;
                for (; i < per; i++) sum += span[i];
                return acc + sum;
            }, acc => Interlocked.Add(ref total, acc));
            double secs = Math.Max(1e-6, sw.Elapsed.TotalSeconds);
            best = Math.Max(best, Bytes / secs / 1e9);
        }
        return best;
    }
}
