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

    internal sealed record AdapterInfo(string Name, string? Version, string? Identity = null, bool Active = false);

    internal sealed record PrimaryAdapter(string Name, string Version, string Identity, int Rank, bool Ambiguous)
    {
        public string Fingerprint => $"{Version}@{Identity}";
    }

    private static string? _driverCache;
    private static DateTime _driverAt;
    private static readonly object DriverCacheGate = new();
    private static readonly TimeSpan DriverCacheTtl = TimeSpan.FromMinutes(10);

    internal static Func<IReadOnlyList<AdapterInfo>> AdapterSource { get; set; } = () => ReadWmiAdapters();
    internal static Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    private static List<AdapterInfo> ReadWmiAdapters() =>
        Infrastructure.Wmi.Query("regressão",
            "SELECT DriverVersion, Name, PNPDeviceID, CurrentHorizontalResolution, CurrentRefreshRate FROM Win32_VideoController",
            o => new AdapterInfo(o.RawStr("Name") ?? "", o.RawStr("DriverVersion"), o.RawStr("PNPDeviceID"),
                (o.UInt("CurrentHorizontalResolution") ?? 0) > 0 || (o.UInt("CurrentRefreshRate") ?? 0) > 0));

    private static int AdapterRank(string? rawName)
    {
        string name = rawName ?? "";
        if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase)) return 2;
        return name.Contains("Arc", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private static string StableIdentity(AdapterInfo adapter)
    {
        string id = (adapter.Identity ?? "").Trim();
        if (id.Length > 0) return id.ToUpperInvariant();
        string name = (adapter.Name ?? "").Trim();
        return name.Length > 0 ? "nome:" + name.ToUpperInvariant() : "desconhecido";
    }

    private static IEnumerable<AdapterInfo> OrderStable(IEnumerable<AdapterInfo> adapters) =>
        adapters.OrderBy(StableIdentity, StringComparer.Ordinal)
                .ThenBy(a => (a.Version ?? "").Trim(), StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => (a.Name ?? "").Trim(), StringComparer.OrdinalIgnoreCase);

    internal static PrimaryAdapter? PickPrimaryAdapter(IEnumerable<AdapterInfo> adapters, string? used = null)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        var eligible = adapters.Where(a =>
        {
            if (string.IsNullOrWhiteSpace(a.Version)) return false;
            return !(a.Name ?? "").Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase);
        }).ToList();
        if (eligible.Count == 0) return null;

        static bool Distinct(IReadOnlyCollection<AdapterInfo> pool) =>
            pool.Select(a => (StableIdentity(a), (a.Version ?? "").Trim().ToUpperInvariant())).Distinct().Count() > 1;

        PrimaryAdapter Build(AdapterInfo a, bool ambiguous) =>
            new(a.Name ?? "", a.Version!.Trim(), StableIdentity(a), AdapterRank(a.Name), ambiguous);

        string usedKey = (used ?? "").Trim();
        if (usedKey.Length > 0)
        {
            var matches = eligible.Where(a =>
                string.Equals((a.Identity ?? "").Trim(), usedKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals((a.Name ?? "").Trim(), usedKey, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count > 0)
            {
                var chosen = OrderStable(matches).First();
                return Build(chosen, matches.Count > 1 && Distinct(matches));
            }
        }

        int maxRank = eligible.Max(a => AdapterRank(a.Name));
        var top = eligible.Where(a => AdapterRank(a.Name) == maxRank).ToList();
        if (top.Count == 1) return Build(top[0], false);

        var active = top.Where(a => a.Active).ToList();
        if (active.Count == 1) return Build(active[0], false);
        var pool = active.Count > 0 ? active : top;
        return Build(OrderStable(pool).First(), Distinct(pool));
    }

    internal static string? PickPrimaryDriver(IEnumerable<(string Name, string? Version)> adapters) =>
        PickPrimaryAdapter(adapters.Select(a => new AdapterInfo(a.Name, a.Version)))?.Version;

    public static void InvalidateDriverCache()
    {
        lock (DriverCacheGate)
        {
            _driverCache = null;
            _driverAt = default;
        }
    }

    internal static string? CurrentDriverFingerprint() => GpuDriverVersion();

    private static string? GpuDriverVersion()
    {
        var now = Clock();
        lock (DriverCacheGate)
        {
            if (_driverCache != null && now - _driverAt < DriverCacheTtl) return _driverCache;
        }
        var picked = PickPrimaryAdapter(AdapterSource());
        string? fingerprint = picked?.Fingerprint;
        if (picked?.Ambiguous == true)
            Infrastructure.AppLog.Info("regressão", "Mais de uma GPU empatada; escolhida por identidade estável: " + picked.Identity);
        lock (DriverCacheGate)
        {
            _driverCache = fingerprint;
            _driverAt = now;
        }
        return fingerprint;
    }

    public static string? DriverVersion(string? fingerprint)
    {
        if (string.IsNullOrWhiteSpace(fingerprint)) return fingerprint;
        int at = fingerprint.IndexOf('@');
        return at > 0 ? fingerprint[..at] : fingerprint;
    }

    private static string? DriverIdentity(string? fingerprint)
    {
        if (string.IsNullOrWhiteSpace(fingerprint)) return null;
        int at = fingerprint.IndexOf('@');
        if (at <= 0 || at == fingerprint.Length - 1) return null;
        return fingerprint[(at + 1)..].Trim();
    }

    public static bool SameDriver(string? a, string? b)
    {
        string? va = DriverVersion(a)?.Trim();
        string? vb = DriverVersion(b)?.Trim();
        if (!string.Equals(va, vb, StringComparison.OrdinalIgnoreCase)) return false;
        string? ia = DriverIdentity(a), ib = DriverIdentity(b);
        if (ia == null || ib == null) return true;
        return string.Equals(ia, ib, StringComparison.OrdinalIgnoreCase);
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
        static bool SameEnv(GameSessionRecord a, GameSessionRecord b) =>
            SameDriver(a.Driver, b.Driver)
            && string.Equals((a.Os ?? "").Trim(), (b.Os ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        var after = same.TakeWhile(s => SameEnv(s, latest)).ToList();
        if (after.Count != MinSessions) return null;
        var older = same.Skip(after.Count).Where(s => s.Driver != null || s.Os != null).ToList();
        if (older.Count == 0) return null;
        var prev = older[0];
        bool driverChanged = !string.Equals(DriverVersion(prev.Driver), DriverVersion(latest.Driver), StringComparison.OrdinalIgnoreCase);
        if (driverChanged) InvalidateDriverCache();
        var before = older.TakeWhile(s => SameEnv(s, prev)).Take(5).ToList();
        if (before.Count < MinSessions) return null;

        double bLow = Median(before.Select(s => s.Low1Fps)), aLow = Median(after.Select(s => s.Low1Fps));
        double bAvg = Median(before.Select(s => s.AvgFps)), aAvg = Median(after.Select(s => s.AvgFps));
        if (bLow <= 0 || bAvg <= 0) return null;
        double lowChange = aLow / bLow - 1, avgChange = aAvg / bAvg - 1;

        string what = driverChanged && latest.Driver != null
            ? $"Driver de vídeo {DriverVersion(prev.Driver) ?? "?"} → {DriverVersion(latest.Driver)}"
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
