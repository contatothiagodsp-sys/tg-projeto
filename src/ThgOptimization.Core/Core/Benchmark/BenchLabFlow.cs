namespace ThgOptimization.Core.Benchmark;

/// <summary>Teste de um ajuste em andamento. Fica salvo: ajuste que exige reiniciar só é medido depois do reboot.</summary>
public sealed record LabTweakRun(string TweakId, string ExperimentId)
{
    public DateTime? AppliedAt { get; init; }
}

public enum LabTweakStep
{
    /// <summary>Ajuste desligado e nada medido: falta o "antes".</summary>
    NeedsBefore,
    ReadyToApply,
    /// <summary>Aplicado, mas ainda sem o reinício que ele exige. Medir agora mediria a configuração antiga.</summary>
    WaitingRestart,
    ReadyToMeasure,
    /// <summary>Já estava ligado sem ser por este teste: não há como medir o "antes".</summary>
    AlreadyApplied,
    /// <summary>Outro ajuste foi aplicado por um teste que não terminou.</summary>
    OtherTestActive,
}

/// <summary>Regras do fluxo do Performance Lab, fora da janela para poderem ser testadas.</summary>
public static class BenchLabFlow
{
    public const int MaxSessions = 200, MaxComparisons = 50, MaxLabelLength = 40;

    /// <summary>Lado que o atalho grava. Num teste de ajuste, depende do estado dele. Null: agora não dá para gravar nenhum dos dois.</summary>
    public static string? HotkeySlot(LabTweakStep? tweakStep, int capturesA, int capturesB) => tweakStep switch
    {
        null => NextSlot(capturesA, capturesB),
        LabTweakStep.NeedsBefore or LabTweakStep.ReadyToApply => "A",
        LabTweakStep.ReadyToMeasure => "B",
        _ => null,
    };

    public static LabTweakStep StepOf(string tweakId, bool tweakIsOn, bool needsRestart, LabTweakRun? run, int capturesBefore, DateTime bootTime)
    {
        if (run is { AppliedAt: not null } && run.TweakId != tweakId) return LabTweakStep.OtherTestActive;
        var mine = run?.TweakId == tweakId ? run : null;
        if (mine?.AppliedAt is { } appliedAt && tweakIsOn)
            return needsRestart && bootTime <= appliedAt ? LabTweakStep.WaitingRestart : LabTweakStep.ReadyToMeasure;
        if (tweakIsOn) return LabTweakStep.AlreadyApplied;
        return mine != null && capturesBefore > 0 ? LabTweakStep.ReadyToApply : LabTweakStep.NeedsBefore;
    }

    /// <summary>
    /// Volta ao estado de antes do teste, que era desligado. Restore devolve o valor guardado na primeira alteração, e esse
    /// valor pode ser o ajuste ligado, se o usuário o tinha ligado e depois desligado: por isso a conferência no fim.
    /// </summary>
    public static bool RevertTweak(Tweak tweak, AppSettings settings)
    {
        tweak.Restore(settings);
        if (tweak.Read() == true) tweak.Write(false, settings);
        return tweak.Read() != true;
    }

    public static (string A, string B) TweakLabels(string title)
    {
        const string Off = "Sem: ", On = "Com: ";
        int room = MaxLabelLength - Off.Length;
        string name = title.Length > room ? title[..(room - 1)] + "…" : title;
        return (Off + name, On + name);
    }

    public static void RememberSession(List<BenchmarkSession> sessions, BenchmarkSession session)
    {
        sessions.Insert(0, session);
        if (sessions.Count > MaxSessions) sessions.RemoveRange(MaxSessions, sessions.Count - MaxSessions);
    }

    /// <summary>Cada teste tem uma linha no histórico: comparar de novo, depois de uma repetição, atualiza a dele.</summary>
    public static void RememberComparison(List<AbComparison> comparisons, AbComparison comparison)
    {
        comparisons.RemoveAll(c => c.ExperimentId == comparison.ExperimentId);
        comparisons.Insert(0, comparison);
        if (comparisons.Count > MaxComparisons) comparisons.RemoveRange(MaxComparisons, comparisons.Count - MaxComparisons);
    }

    public static string HistoryLine(AbComparison c)
    {
        string rule = c.MixedPercentileRule ? " · 1% low: regra anterior em uma das capturas"
            : c.UsesPreviousPercentileRule ? " · 1% low: regra anterior" : "";
        return $"{c.A.ConfigLabel} vs {c.B.ConfigLabel} · {c.A.Game} · {c.Verdict} · {c.ComparedAt:dd/MM/yyyy HH:mm}{rule}";
    }

    /// <summary>Captura interrompida antes disso não representa as outras, e é descartada.</summary>
    public const double MinKeptSeconds = 30;

    /// <summary>Margem pedida ao PresentMon além dos 30 s úteis, para garantir a janela mesmo com perda nas bordas.</summary>
    public const double CaptureMarginSeconds = 2;

    /// <summary>Intervalo entre frames acima disso indica pausa ou suspensão do jogo: a captura é descartada.</summary>
    public const double PauseGapMs = 1000;

    /// <summary>Duração solicitada, duração útil depois do recorte, frames usados e motivo (aceita ou descarte).</summary>
    public sealed record LabCaptureCheck(bool Accepted, double RequestedSeconds, double UsefulSeconds, IReadOnlyList<double> Frames, string Reason);

    /// <summary>
    /// Confere a captura A/B: recusa troca de jogo, pausa e captura curta; tira metade da sobra de cada borda e usa a mesma
    /// janela estável de <see cref="MinKeptSeconds"/> s nos dois lados. Devolve também o registro do que foi pedido e usado.
    /// </summary>
    public static LabCaptureCheck CheckCapture(double requestedSeconds, IReadOnlyList<double> frameTimesMs, string? gameAtStart, string? gameAtEnd)
    {
        if (!string.Equals(gameAtStart, gameAtEnd, StringComparison.OrdinalIgnoreCase))
            return new(false, requestedSeconds, 0, Array.Empty<double>(),
                $"O jogo mudou durante a captura ({gameAtStart} → {gameAtEnd ?? "fechado"}): captura descartada.");

        double available = 0;
        foreach (double ft in frameTimesMs)
        {
            if (!double.IsFinite(ft) || ft < 0) continue;
            if (ft > PauseGapMs)
                return new(false, requestedSeconds, 0, Array.Empty<double>(),
                    $"Pausa detectada na captura (intervalo de {ft:0} ms entre frames): captura descartada.");
            available += ft;
        }
        available /= 1000.0;

        if (available < MinKeptSeconds)
            return new(false, requestedSeconds, available, Array.Empty<double>(),
                $"Captura curta demais ({available:0.00} s de frames, mínimo {MinKeptSeconds:0} s úteis): descartada.");

        // Metade da sobra sai do começo e metade do fim; usa a primeira janela que cobre os 30 s úteis.
        double dropMs = (available - MinKeptSeconds) * 1000.0 / 2.0;
        int start = 0;
        double skipped = 0;
        while (start < frameTimesMs.Count && skipped < dropMs)
        {
            double ft = frameTimesMs[start];
            if (double.IsFinite(ft) && ft >= 0) skipped += ft;
            start++;
        }

        var kept = new List<double>();
        double sum = 0;
        for (int i = start; i < frameTimesMs.Count; i++)
        {
            double ft = frameTimesMs[i];
            if (!double.IsFinite(ft) || ft < 0) continue;
            kept.Add(ft);
            sum += ft;
            if (sum / 1000.0 >= MinKeptSeconds) break;
        }
        if (sum / 1000.0 < MinKeptSeconds)
            return new(false, requestedSeconds, available, Array.Empty<double>(),
                $"Captura curta demais ({available:0.00} s de frames, mínimo {MinKeptSeconds:0} s úteis): descartada.");
        return new(true, requestedSeconds, Math.Round(sum / 1000.0, 3), kept, "aceita");
    }

    /// <summary>A repetição vai para o lado com menos capturas, para os dois crescerem juntos.</summary>
    public static string NextSlot(int capturesA, int capturesB) => capturesA <= capturesB ? "A" : "B";

    /// <summary>Comparar jogos diferentes não mede nada. Mensagem para o usuário, ou null se estiver tudo certo.</summary>
    public static string? GameConflict(string? experimentGame, string foregroundGame) =>
        experimentGame != null && !string.Equals(experimentGame, foregroundGame, StringComparison.OrdinalIgnoreCase)
            ? $"Este teste é de {experimentGame}, mas {foregroundGame} está em primeiro plano. Volte ao jogo ou comece um NOVO TESTE."
            : null;

    /// <summary>Resumo estatístico unificado do Laboratório A/B baseado em PresentMon (Avg, 1% Low, P99, GPU Busy, Latência).</summary>
    public static string SummarizePresentMonAb(IReadOnlyList<PresentMonSummary> beforeRuns, IReadOnlyList<PresentMonSummary> afterRuns)
    {
        if (beforeRuns.Count < Intelligence.ExperimentEvaluator.MinRuns || afterRuns.Count < Intelligence.ExperimentEvaluator.MinRuns)
            return $"Coleta incompleta: necessárias {Intelligence.ExperimentEvaluator.MinRuns} rodadas antes e {Intelligence.ExperimentEvaluator.MinRuns} depois (atual: {beforeRuns.Count} e {afterRuns.Count}).";

        double Med(IReadOnlyList<PresentMonSummary> s, Func<PresentMonSummary, double?> sel)
        {
            var vals = s.Select(sel).Where(v => v is double d && double.IsFinite(d)).Select(v => v!.Value).OrderBy(x => x).ToList();
            if (vals.Count == 0) return double.NaN;
            int mid = vals.Count / 2;
            return vals.Count % 2 == 1 ? vals[mid] : (vals[mid - 1] + vals[mid]) / 2.0;
        }

        double bAvg = Med(beforeRuns, x => x.AvgFps), aAvg = Med(afterRuns, x => x.AvgFps);
        double bLow = Med(beforeRuns, x => x.Low1Fps), aLow = Med(afterRuns, x => x.Low1Fps);
        double bLat = Med(beforeRuns, x => x.AvgDisplayLatencyMs), aLat = Med(afterRuns, x => x.AvgDisplayLatencyMs);
        double bBusy = Med(beforeRuns, x => x.GpuBusyRatio * 100), aBusy = Med(afterRuns, x => x.GpuBusyRatio * 100);
        double lowDelta = bLow > 0 ? (aLow - bLow) / bLow * 100.0 : 0;

        string latPart = double.IsFinite(bLat) && double.IsFinite(aLat) ? $" · Latência {bLat:0.0} → {aLat:0.0} ms" : "";
        string busyPart = double.IsFinite(bBusy) && double.IsFinite(aBusy) ? $" · GPU Busy {bBusy:0}% → {aBusy:0}%" : "";
        return $"Avg {bAvg:0.0} → {aAvg:0.0} FPS · 1% Low {bLow:0.0} → {aLow:0.0} FPS ({lowDelta:+0.#;-0.#;0}%){busyPart}{latPart}";
    }
}
