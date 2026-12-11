namespace ThgOptimization;

public sealed record AppAlert(string Title, string Text);

/// <summary>
/// Alertas com o app minimizado na bandeja: temperatura alta por um minuto seguido (CPU e GPU), disco ou bateria que pioraram
/// desde a última leitura. Cada aviso tem intervalo mínimo, para não virar barulho. A decisão fica aqui, sem sensores:
/// quem chama passa as leituras e mostra o aviso.
/// </summary>
public sealed class BackgroundAlerts
{
    /// <summary>CPU: 100 °C (Ryzen 7000/9000 trabalham em 95 °C por projeto; 100 °C já é o corte das Intel). GPU: 90 °C na leitura do núcleo.</summary>
    public const double CpuLimitC = 100, GpuLimitC = 90;
    public static readonly TimeSpan Sustain = TimeSpan.FromSeconds(60), Cooldown = TimeSpan.FromMinutes(30);

    private DateTime? _cpuHotSince, _gpuHotSince;
    private readonly Dictionary<string, DateTime> _lastShown = new();

    /// <summary>Uma leitura por chamada (a cada segundo, mais ou menos). Avisa uma vez quando passa do limite por <see cref="Sustain"/>.</summary>
    public AppAlert? Temperature(double? cpuC, double? gpuC, DateTime now)
    {
        var cpu = Check("cpu", cpuC, CpuLimitC, ref _cpuHotSince, now,
            t => new AppAlert("Processador muito quente", $"A CPU está em {t:0} °C há mais de um minuto. Confira o cooler e a pasta térmica; se houver overclock ou PBO, volte um passo."));
        var gpu = Check("gpu", gpuC, GpuLimitC, ref _gpuHotSince, now,
            t => new AppAlert("Placa de vídeo muito quente", $"A GPU está em {t:0} °C há mais de um minuto. Confira a ventilação do gabinete e as fans da placa; se houver overclock, volte um passo."));
        return cpu ?? gpu;
    }

    private AppAlert? Check(string key, double? temp, double limit, ref DateTime? hotSince, DateTime now, Func<double, AppAlert> make)
    {
        if (temp is not double t || t < limit) { hotSince = null; return null; }
        hotSince ??= now;
        if (now - hotSince.Value < Sustain) return null;
        if (_lastShown.TryGetValue(key, out var last) && now - last < Cooldown) return null;
        _lastShown[key] = now;
        return make(t);
    }

    private static int Rank(DiskVerdict v) => v switch { DiskVerdict.Good => 0, DiskVerdict.Warning => 1, DiskVerdict.Critical => 2, _ => -1 };

    /// <summary>
    /// Discos e bateria que pioraram desde a última leitura guardada ("chave=veredito"). Primeira leitura de um item só guarda,
    /// sem avisar; leitura desconhecida não muda nada. Devolve os avisos e a lista nova para guardar.
    /// </summary>
    public static (List<AppAlert> Alerts, List<string> Known) HealthChanges(IEnumerable<DiskHealthCard> cards, IReadOnlyList<string> known)
    {
        var map = known.Select(k => k.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
        var alerts = new List<AppAlert>();
        foreach (var c in cards)
        {
            if (c.Verdict == DiskVerdict.Unknown) continue;
            string key = (c.Serial.Length > 0 ? c.Serial : c.Title).Replace('=', '_');
            if (map.TryGetValue(key, out var before) && Enum.TryParse<DiskVerdict>(before, out var b) && Rank(c.Verdict) > Rank(b))
                alerts.Add(new AppAlert($"{c.Title}: {c.VerdictText}",
                    c.Verdict == DiskVerdict.Critical
                        ? "A saúde piorou para crítica. Faça backup dos seus arquivos agora." + (c.Reasons.Length > 0 ? " " + c.Reasons : "")
                        : "A saúde piorou desde a última leitura. Vale fazer backup e acompanhar." + (c.Reasons.Length > 0 ? " " + c.Reasons : "")));
            map[key] = c.Verdict.ToString();
        }
        return (alerts, map.Select(kv => $"{kv.Key}={kv.Value}").OrderBy(s => s, StringComparer.Ordinal).ToList());
    }
}
