namespace ThgOptimization.Core.Benchmark;

/// <summary>Uma leitura por segundo durante o stress. Null = sensor sem valor naquele momento.</summary>
public readonly record struct StressSample(double Seconds, double? CpuTempC, double? CpuPowerW, double? CpuClockMhz, double? GpuTempC);

public enum ThrottleKind { NotEnoughData, None, Thermal, Power, Other }

public sealed record ThrottleReport(ThrottleKind Kind, double? EarlyClockMhz, double? LateClockMhz, double? EarlyPowerW, double? LatePowerW,
                                    double? MaxCpuTempC, double? MaxGpuTempC, double SecondsHot)
{
    public double? ClockDropPercent => EarlyClockMhz is > 0 and var e && LateClockMhz is double l ? (e - l) / e * 100 : null;

    public string Text => Kind switch
    {
        ThrottleKind.NotEnoughData => "Throttling: precisa de pelo menos 2 minutos de teste com leitura de clock para avaliar.",
        ThrottleKind.None => $"Sem throttling: o clock se manteve ({EarlyClockMhz:0} → {LateClockMhz:0} MHz).",
        ThrottleKind.Thermal => $"Throttling térmico: o clock caiu {ClockDropPercent:0.#}% ({EarlyClockMhz:0} → {LateClockMhz:0} MHz) com a CPU a até {MaxCpuTempC:0} °C. " +
                                "Melhore o resfriamento: curva dos fans, pasta térmica ou o cooler.",
        ThrottleKind.Power => $"Limite de potência: o clock caiu {ClockDropPercent:0.#}% e a potência de {EarlyPowerW:0} para {LatePowerW:0} W sem calor alto. " +
                              "É o limite da placa (PPT/PL1), não temperatura.",
        _ => $"O clock caiu {ClockDropPercent:0.#}% ({EarlyClockMhz:0} → {LateClockMhz:0} MHz) sem calor nem queda de potência: pode ser limite de corrente (EDC/TDC) ou da placa-mãe.",
    } + (SecondsHot > 0 ? $" Tempo acima de {ThrottleAnalyzer.HotC:0} °C: {SecondsHot / 60:0.#} min." : "")
      + (MaxGpuTempC is double g ? $" GPU máx. {g:0} °C." : "");
}

/// <summary>
/// Compara o começo do teste (do segundo 15 ao 75, depois do clock subir) com o último minuto. Queda de 3% ou mais é throttling;
/// a causa vem da temperatura e da potência no mesmo intervalo.
/// </summary>
public static class ThrottleAnalyzer
{
    public const double HotC = 90;
    private const double DropThreshold = 3;

    public static ThrottleReport Analyze(IReadOnlyList<StressSample> samples)
    {
        double? maxCpu = Max(samples, s => s.CpuTempC), maxGpu = Max(samples, s => s.GpuTempC);
        double hot = 0;
        for (int i = 1; i < samples.Count; i++)
            if (samples[i].CpuTempC >= HotC) hot += samples[i].Seconds - samples[i - 1].Seconds;

        double end = samples.Count > 0 ? samples[^1].Seconds : 0;
        var early = samples.Where(s => s.Seconds >= 15 && s.Seconds <= 75).ToList();
        var late = samples.Where(s => s.Seconds >= Math.Max(end - 60, 75)).ToList();
        double? ec = Avg(early, s => s.CpuClockMhz), lc = Avg(late, s => s.CpuClockMhz);
        double? ep = Avg(early, s => s.CpuPowerW), lp = Avg(late, s => s.CpuPowerW);
        if (end < 120 || ec is not > 0 || lc is null || early.Count < 10 || late.Count < 10)
            return new ThrottleReport(ThrottleKind.NotEnoughData, ec, lc, ep, lp, maxCpu, maxGpu, hot);

        double drop = (ec.Value - lc.Value) / ec.Value * 100;
        double? lateTemp = Avg(late, s => s.CpuTempC);
        ThrottleKind kind =
            drop < DropThreshold ? ThrottleKind.None :
            lateTemp >= HotC || maxCpu >= StressTester.DefaultCpuTempCutoffC - 2 ? ThrottleKind.Thermal :
            ep is > 0 && lp is double l && (ep.Value - l) / ep.Value * 100 >= 5 ? ThrottleKind.Power :
            ThrottleKind.Other;
        return new ThrottleReport(kind, ec, lc, ep, lp, maxCpu, maxGpu, hot);
    }

    private static double? Avg(List<StressSample> s, Func<StressSample, double?> f)
    {
        var v = s.Select(f).Where(x => x is > 0).Select(x => x!.Value).ToList();
        return v.Count > 0 ? v.Average() : null;
    }

    private static double? Max(IReadOnlyList<StressSample> s, Func<StressSample, double?> f)
    {
        double? m = null;
        foreach (var x in s) if (f(x) is > 0 and var v && (m == null || v > m)) m = v;
        return m;
    }
}
