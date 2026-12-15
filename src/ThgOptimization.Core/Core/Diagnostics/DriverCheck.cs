using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Intelligence;

namespace ThgOptimization.Core.Diagnostics;

/// <summary>
/// Verificação depois de atualizar o driver de vídeo: guarda a medição rápida do sistema junto com a versão do driver; quando a versão
/// muda, avisa e compara a nova medição com a antiga e o FPS dos jogos antes e depois da troca.
/// </summary>
public static class DriverCheck
{
    public static bool Changed(string? baselineDriver, string? currentDriver) =>
        !string.IsNullOrEmpty(baselineDriver) && !string.IsNullOrEmpty(currentDriver)
        && !UpdateRegression.SameDriver(baselineDriver, currentDriver);

    public static string Status(string? baselineDriver, string? currentDriver, QuickValidationSnapshot? baseline)
    {
        string cur = string.IsNullOrEmpty(currentDriver) ? "desconhecido" : UpdateRegression.DriverVersion(currentDriver)!;
        string old = string.IsNullOrEmpty(baselineDriver) ? "desconhecido" : UpdateRegression.DriverVersion(baselineDriver)!;
        if (baseline == null || string.IsNullOrEmpty(baselineDriver))
            return $"Driver de vídeo atual: {cur}. Ainda não há medição de referência: clique em Medir agora para guardar uma. Depois de atualizar o driver, meça de novo para comparar.";
        if (Changed(baselineDriver, currentDriver))
            return $"O driver de vídeo mudou de {old} para {cur} desde a medição de {baseline.Timestamp:dd/MM HH:mm}. Clique em Medir agora para ver se algo piorou.";
        return $"Driver de vídeo {cur}, o mesmo da medição de referência ({baseline.Timestamp:dd/MM HH:mm}).";
    }

    /// <summary>Jogos com sessões nos dois drivers: compara a mediana do 1% low e do FPS médio (sessões de 3 min ou mais).</summary>
    public static IReadOnlyList<UpdateRegression.Finding> GameDeltas(IReadOnlyList<GameSessionRecord> sessions, string? oldDriver, string? newDriver)
    {
        var list = new List<UpdateRegression.Finding>();
        if (!Changed(oldDriver, newDriver)) return list;
        static double Median(IEnumerable<double> v)
        {
            var s = v.OrderBy(x => x).ToList();
            return s.Count == 0 ? 0 : s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
        }
        foreach (var g in sessions.Where(s => s.Minutes >= UpdateRegression.MinMinutes && s.Low1Fps > 0)
                                  .GroupBy(s => s.Game, StringComparer.OrdinalIgnoreCase))
        {
            var before = g.Where(s => UpdateRegression.SameDriver(s.Driver, oldDriver)).ToList();
            var after = g.Where(s => UpdateRegression.SameDriver(s.Driver, newDriver)).ToList();
            if (before.Count == 0 || after.Count == 0) continue;
            double bLow = Median(before.Select(s => s.Low1Fps)), aLow = Median(after.Select(s => s.Low1Fps));
            double bAvg = Median(before.Select(s => s.AvgFps)), aAvg = Median(after.Select(s => s.AvgFps));
            bool worse = bLow > 0 && aLow / bLow - 1 <= -UpdateRegression.Threshold;
            list.Add(new UpdateRegression.Finding(g.Key, $"driver {UpdateRegression.DriverVersion(oldDriver)} → {UpdateRegression.DriverVersion(newDriver)}", bLow, aLow, bAvg, aAvg, worse));
        }
        return list.OrderByDescending(f => f.Worse).ThenBy(f => f.Low1Change).ToList();
    }

    public static string Report(QuickValidationSnapshot? baseline, QuickValidationSnapshot now, IReadOnlyList<UpdateRegression.Finding> games)
    {
        var lines = new List<string>();
        if (baseline != null)
        {
            var cmp = QuickSystemValidator.Compare(baseline, now);
            lines.Add(cmp.Headline);
            lines.AddRange(cmp.Rows.Select(r => $"• {r.Metric}: {r.Before} → {r.After} ({r.DeltaText})"));
        }
        else
        {
            lines.Add($"Medição guardada como referência: CPU {now.CpuResponseScore:0.#} pts · Banda {now.RamBandwidthGBs:0.0} GB/s · Latência {now.RamLatencyNs:0.0} ns.");
        }
        foreach (var f in games)
            lines.Add($"• {f.Game}: 1% low {f.BeforeLow1:0} → {f.AfterLow1:0} FPS ({f.Low1Change:+0%;-0%;0%}) · médio {f.BeforeAvg:0} → {f.AfterAvg:0}{(f.Worse ? " · PIOROU" : "")}");
        if (games.Any(f => f.Worse))
            lines.Add("Algum jogo piorou com o driver novo. Se continuar depois de reiniciar, volte ao driver anterior com o DDU (aba Otimizar).");
        return string.Join("\n", lines);
    }

    /// <summary>Mudanças conhecidas no PC: trocas do driver de vídeo vistas nas sessões de jogo e ações automáticas aplicadas.</summary>
    public static List<PcChange> KnownChanges(IReadOnlyList<GameSessionRecord> sessions, IEnumerable<ActionRecord> journal)
    {
        var list = new List<PcChange>();
        string? last = null;
        foreach (var s in sessions.Where(s => !string.IsNullOrEmpty(s.Driver)).OrderBy(s => s.Start))
        {
            if (last != null && !UpdateRegression.SameDriver(last, s.Driver))
                list.Add(new PcChange(s.Start, $"driver de vídeo trocado ({UpdateRegression.DriverVersion(last)} → {UpdateRegression.DriverVersion(s.Driver)})"));
            last = s.Driver;
        }
        foreach (var a in journal.Where(a => a.Status == ActionStatus.Applied))
            list.Add(new PcChange(a.At, $"ajuste automático: {a.ActionName}" + (a.GameName != null ? $" ({a.GameName})" : "")));
        return list.OrderBy(c => c.Time).ToList();
    }
}
