using System.Diagnostics;
using System.Runtime.InteropServices;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Core.Benchmark;

/// <summary>Resultado de um núcleo físico. Lp = processador lógico usado (o primeiro thread do núcleo).</summary>
public sealed record CoreResult(int Core, ushort Group, int Lp, long Batches, long Errors, TimeSpan Elapsed, bool Pinned)
{
    public bool Failed => Errors > 0;
    public string Line => $"Núcleo {Core,2} (lógico {Lp,2}): " +
        (!Pinned ? "não foi possível prender o teste neste núcleo" :
         Failed ? $"ERRO · {Errors} erro(s) em {Batches:N0} lotes" : $"ok · {Batches:N0} lotes conferidos");
}

public sealed record PerCoreReport(IReadOnlyList<CoreResult> Cores, TimeSpan PerCore, bool Cancelled)
{
    public IEnumerable<CoreResult> FailedCores => Cores.Where(c => c.Failed);
    public bool Passed => !Cancelled && Cores.Count > 0 && Cores.All(c => c.Pinned && !c.Failed);

    public string Summary()
    {
        var bad = FailedCores.ToList();
        string head = Cancelled ? "Interrompido" :
            bad.Count > 0 ? $"REPROVADO · {bad.Count} núcleo(s) com erro: {string.Join(", ", bad.Select(c => c.Core))}" :
            Passed ? $"APROVADO · {Cores.Count} núcleos sem erro ({PerCore.TotalSeconds:0} s cada)" : "Inconclusivo";
        var lines = new List<string> { head };
        if (bad.Count > 0)
            lines.Add("Num Ryzen, aumente (deixe menos negativo) o Curve Optimizer desses núcleos em 2 a 5 passos e teste de novo. Em Intel, reduza o undervolt.");
        lines.AddRange(Cores.Select(c => c.Line));
        return string.Join("\n", lines);
    }
}

/// <summary>
/// Teste por núcleo, no modelo do CoreCycler: carga conferida (o mesmo lote do stress) num núcleo de cada vez. Com só um núcleo
/// ocupado ele sobe ao boost máximo, que é onde um Curve Optimizer ou undervolt agressivo erra; com todos ocupados o clock cai e o
/// erro não aparece. Cada núcleo físico é testado pelo seu primeiro thread lógico.
/// </summary>
public sealed class PerCoreTest
{
    private int _current = -1, _done;
    public int CurrentCore => Volatile.Read(ref _current);
    public int CoresDone => Volatile.Read(ref _done);
    public int CoresTotal { get; private set; }

    /// <summary>Só nos testes: estraga o lote do núcleo com esse índice na lista.</summary>
    internal int InjectErrorAt { get; init; } = -1;

    /// <summary>Primeiro thread lógico de cada núcleo físico, em ordem.</summary>
    public static IReadOnlyList<(int Core, ushort Group, byte Index)> PhysicalCores(IReadOnlyList<LogicalCpu> cpus)
    {
        var list = new List<(int, ushort, byte)>();
        var seen = new HashSet<(ushort, int)>();
        foreach (var c in cpus.OrderBy(c => c.Group).ThenBy(c => c.Index))
            if (seen.Add((c.Group, c.CoreId))) list.Add((list.Count, c.Group, c.Index));
        return list;
    }

    public PerCoreReport Run(TimeSpan perCore, CancellationToken ct, IReadOnlyList<(int Core, ushort Group, byte Index)>? cores = null,
                             bool stopOnError = false)
    {
        cores ??= PhysicalCores(CpuTopologySnapshot.Current.Cpus);
        if (cores.Count == 0)
            cores = Enumerable.Range(0, Math.Min(64, Environment.ProcessorCount)).Select(i => (i, (ushort)0, (byte)i)).ToList();
        CoresTotal = cores.Count;
        Volatile.Write(ref _done, 0);
        ulong expected = CpuKernel.Reference;
        var results = new List<CoreResult>();
        bool cancelled = false;
        for (int i = 0; i < cores.Count; i++)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            var (core, group, index) = cores[i];
            Volatile.Write(ref _current, core);
            CoreResult? r = null;
            int inject = i == InjectErrorAt ? 1 : 0;
            // Thread própria: a afinidade presa não vaza para o pool do .NET.
            var t = new Thread(() => r = RunOn(core, group, index, perCore, expected, inject, ct)) { IsBackground = true, Name = $"Teste núcleo {core}" };
            t.Start();
            t.Join();
            results.Add(r!);
            Volatile.Write(ref _done, i + 1);
            if (stopOnError && r!.Failed) break;
        }
        Volatile.Write(ref _current, -1);
        return new PerCoreReport(results, perCore, cancelled || ct.IsCancellationRequested);
    }

    private static CoreResult RunOn(int core, ushort group, byte index, TimeSpan perCore, ulong expected, int inject, CancellationToken ct)
    {
        bool pinned = Pin(group, index);
        var sw = Stopwatch.StartNew();
        long batches = 0, errors = 0;
        if (pinned)
        {
            var state = CpuKernel.NewState();
            while (sw.Elapsed < perCore && !ct.IsCancellationRequested)
            {
                ulong got = CpuKernel.Run(state);
                if (inject-- > 0) got ^= 1;
                batches++;
                if (got != expected) errors++;
            }
        }
        return new CoreResult(core, group, (group * 64) + index, batches, errors, sw.Elapsed, pinned);
    }

    private static bool Pin(ushort group, byte index)
    {
        if (index >= 64) return false;
        var aff = new NativePerfApi.GROUP_AFFINITY { Mask = (nuint)(1UL << index), Group = group };
        return NativePerfApi.SetThreadGroupAffinity(GetCurrentThread(), ref aff, out _);
    }

    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetCurrentThread();
}
