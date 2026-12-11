using Microsoft.Win32;

namespace ThgOptimization.Core.Intelligence;

/// <summary>
/// Alerta de piora depois de atualização (2.4): cada sessão de jogo guarda a versão do driver de vídeo e a build do Windows.
/// Quando uma delas muda e o mesmo jogo passa a rodar pior que antes, o tHg avisa com os números, em vez de o jogador
/// descobrir semanas depois que "o jogo ficou pesado". Também avisa quando melhorou, para a atualização ganhar o crédito.
/// </summary>
public static class UpdateRegression
{
    /// <summary>Queda mínima, em fração, para chamar de piora (abaixo disso é ruído normal entre partidas).</summary>
    public const double Threshold = 0.08;
    /// <summary>Sessões mínimas de cada lado da atualização e duração mínima de cada uma.</summary>
    public const int MinSessions = 2;
    public const double MinMinutes = 3;

    public sealed record Finding(string Game, string What, double BeforeLow1, double AfterLow1, double BeforeAvg, double AfterAvg, bool Worse)
    {
        public double Low1Change => BeforeLow1 > 0 ? AfterLow1 / BeforeLow1 - 1 : 0;
        public double AvgChange => BeforeAvg > 0 ? AfterAvg / BeforeAvg - 1 : 0;

        public string Title => Worse ? $"{Game} piorou depois da atualização" : $"{Game} melhorou depois da atualização";

        public string Text =>
            $"{What}: 1% low {BeforeLow1:0} → {AfterLow1:0} FPS ({Low1Change:+0%;-0%}), média {BeforeAvg:0} → {AfterAvg:0} FPS ({AvgChange:+0%;-0%}). " +
            (Worse ? "Vale limpar o cache de shaders e, se continuar, voltar o driver anterior (Otimizar › DDU)."
                   : "");
    }

    /// <summary>Impressão digital do ambiente agora: driver de vídeo e build do Windows.</summary>
    public static (string? Driver, string Os) Fingerprint()
    {
        string os = Environment.OSVersion.Version.Build.ToString();
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (k?.GetValue("UBR") is int ubr) os += "." + ubr;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { }
        return (GpuDriverVersion(), os);
    }

    private static string? _driverCache;
    private static DateTime _driverAt;

    /// <summary>Escolhe a versão do driver da GPU principal dentre os adaptadores conectados.</summary>
    internal static string? PickPrimaryDriver(IEnumerable<(string Name, string? Version)> adapters)
    {
        string? best = null;
        int bestRank = -1;
        foreach (var (rawName, version) in adapters)
        {
            if (string.IsNullOrWhiteSpace(version)) continue;
            string name = rawName ?? "";
            if (name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase)) continue;

            // Dedicada (NVIDIA ou Radeon RX) que aparecer primeiro vence; Arc só vence integradas/demais.
            int rank = name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                       || name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase)
                ? 2
                : name.Contains("Arc", StringComparison.OrdinalIgnoreCase)
                    ? 1
                    : 0;

            if (rank > bestRank)
            {
                bestRank = rank;
                best = version;
            }
        }
        return best;
    }

    private static string? GpuDriverVersion()
    {
        if (_driverCache != null && DateTime.Now - _driverAt < TimeSpan.FromMinutes(10)) return _driverCache;
        var adapters = Infrastructure.Wmi.Query("regressão", "SELECT DriverVersion, Name FROM Win32_VideoController",
            o => (Name: o.RawStr("Name") ?? "", Version: o.RawStr("DriverVersion")));
        _driverCache = PickPrimaryDriver(adapters);
        _driverAt = DateTime.Now;
        return _driverCache;
    }

    /// <summary>
    /// Compara as sessões do jogo de <paramref name="latest"/> com o mesmo ambiente dela contra as do ambiente anterior.
    /// <paramref name="sessions"/> vem da mais nova para a mais antiga (como em AppSettings.GameSessions) e inclui latest.
    /// Só avisa uma vez por troca: quando latest é exatamente a <see cref="MinSessions"/>ª sessão no ambiente novo.
    /// </summary>
    public static Finding? Check(IReadOnlyList<GameSessionRecord> sessions, GameSessionRecord latest)
    {
        if (latest.Driver == null && latest.Os == null) return null;
        var same = sessions.Where(s => s.Game == latest.Game && s.Minutes >= MinMinutes && s.Low1Fps > 0 && s.Start > latest.Start.AddDays(-90)).ToList();
        string Key(GameSessionRecord s) => $"{s.Driver}|{s.Os}";
        string now = Key(latest);
        var after = same.TakeWhile(s => Key(s) == now).ToList();
        if (after.Count != MinSessions) return null;
        var older = same.Skip(after.Count).Where(s => s.Driver != null || s.Os != null).ToList();
        if (older.Count == 0) return null;
        string prevKey = Key(older[0]);
        var before = older.TakeWhile(s => Key(s) == prevKey).Take(5).ToList();
        if (before.Count < MinSessions) return null;

        double bLow = Median(before.Select(s => s.Low1Fps)), aLow = Median(after.Select(s => s.Low1Fps));
        double bAvg = Median(before.Select(s => s.AvgFps)), aAvg = Median(after.Select(s => s.AvgFps));
        if (bLow <= 0 || bAvg <= 0) return null;
        double lowChange = aLow / bLow - 1, avgChange = aAvg / bAvg - 1;

        var prev = older[0];
        string what = prev.Driver != latest.Driver && latest.Driver != null
            ? $"Driver de vídeo {prev.Driver ?? "?"} → {latest.Driver}"
            : $"Windows build {prev.Os ?? "?"} → {latest.Os}";

        if (lowChange <= -Threshold || avgChange <= -Threshold)
            return new Finding(latest.Game, what, bLow, aLow, bAvg, aAvg, Worse: true);
        if (lowChange >= Threshold && avgChange > -0.02)
            return new Finding(latest.Game, what, bLow, aLow, bAvg, aAvg, Worse: false);
        return null;
    }

    private static double Median(IEnumerable<double> values)
    {
        var v = values.OrderBy(x => x).ToArray();
        if (v.Length == 0) return 0;
        return v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2;
    }
}
