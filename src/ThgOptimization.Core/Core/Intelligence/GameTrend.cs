namespace ThgOptimization.Core.Intelligence;

public enum TrendKind { NotEnoughData, Better, Worse, Stable }

/// <summary>Tendência de um jogo: o 1% low das últimas sessões contra o das anteriores (medianas, sem as sessões destoantes).</summary>
public sealed record GameTrendResult(string Game, TrendKind Kind, double? RecentLow1, double? OlderLow1, double? RecentAvg, int Sessions, double[] Low1Series)
{
    public double? ChangePct => RecentLow1 is double r && OlderLow1 is double o && o > 0 ? (r / o - 1) * 100 : null;

    public string Text => Kind switch
    {
        TrendKind.NotEnoughData => $"{Game}: {Sessions} sessão(ões). A tendência aparece a partir de {GameTrend.MinSessions}.",
        TrendKind.Better => $"{Game}: melhorando · 1% low {OlderLow1:0} → {RecentLow1:0} FPS ({ChangePct:+0;-0}%) em {Sessions} sessões",
        TrendKind.Worse => $"{Game}: piorando · 1% low {OlderLow1:0} → {RecentLow1:0} FPS ({ChangePct:+0;-0}%) em {Sessions} sessões. Veja o diagnóstico da última sessão.",
        _ => $"{Game}: estável · 1% low perto de {RecentLow1:0} FPS, FPS médio {RecentAvg:0} em {Sessions} sessões",
    };
}

public static class GameTrend
{
    public const int MinSessions = 4, Recent = 3;
    public const double ChangeThreshold = 0.07;

    /// <summary><paramref name="history"/> da mais nova para a mais antiga, como em GameIntelProfile.History.</summary>
    public static GameTrendResult Of(string game, IReadOnlyList<SessionSummary> history)
    {
        var valid = history.Where(h => !h.Outlier && h.Low1Fps is > 0).ToList();
        var series = valid.Take(20).Reverse().Select(h => h.Low1Fps!.Value).ToArray();
        if (valid.Count < MinSessions)
            return new GameTrendResult(game, TrendKind.NotEnoughData, Median(valid.Select(h => h.Low1Fps!.Value)), null, Median(valid.Where(h => h.AvgFps > 0).Select(h => h.AvgFps!.Value)), valid.Count, series);
        var recent = valid.Take(Recent).ToList();
        var older = valid.Skip(Recent).Take(10).ToList();
        double? r = Median(recent.Select(h => h.Low1Fps!.Value)), o = Median(older.Select(h => h.Low1Fps!.Value));
        double? avg = Median(recent.Where(h => h.AvgFps > 0).Select(h => h.AvgFps!.Value));
        var kind = r is double rv && o is double ov && ov > 0
            ? (rv / ov - 1) >= ChangeThreshold ? TrendKind.Better : (rv / ov - 1) <= -ChangeThreshold ? TrendKind.Worse : TrendKind.Stable
            : TrendKind.NotEnoughData;
        return new GameTrendResult(game, kind, r, o, avg, valid.Count, series);
    }

    private static double? Median(IEnumerable<double> values)
    {
        var s = values.OrderBy(x => x).ToList();
        if (s.Count == 0) return null;
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }
}
