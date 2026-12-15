using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Core.Diagnostics;

public enum SelfTestStatus { Ok, Failed, Unavailable, Skipped }

public static class SelfTestStatusText
{
    public static string Label(SelfTestStatus status) => status switch
    {
        SelfTestStatus.Ok => "ok",
        SelfTestStatus.Failed => "falhou",
        SelfTestStatus.Unavailable => "indisponível",
        SelfTestStatus.Skipped => "ignorado",
        _ => "desconhecido",
    };
}

public sealed record SelfTestProbeResult(SelfTestStatus Status, string Detail)
{
    public static SelfTestProbeResult Ok(string detail) => new(SelfTestStatus.Ok, detail);
    public static SelfTestProbeResult Failed(string detail) => new(SelfTestStatus.Failed, detail);
    public static SelfTestProbeResult Unavailable(string detail) => new(SelfTestStatus.Unavailable, detail);
    public static SelfTestProbeResult Skipped(string detail) => new(SelfTestStatus.Skipped, detail);
}

public sealed record SelfTestSensorResults(
    SelfTestProbeResult Cpu,
    SelfTestProbeResult Gpu,
    SelfTestProbeResult Motherboard,
    SelfTestProbeResult PawnIo);

public sealed record SelfTestAgentResult(
    SelfTestProbeResult Responds,
    string? Version);

public sealed record SelfTestTweakInfo(string Id, string Title);

public enum SelfTestGpuApi { Adlx, Nvml, Nvapi }

public interface ISelfTestProvider
{
    SelfTestSensorResults ReadSensors();
    SelfTestAgentResult ReadAgent();
    SelfTestProbeResult CheckFrameEtw();
    SelfTestProbeResult CheckPresentMon();
    SelfTestProbeResult CheckVault();
    IReadOnlyList<SelfTestTweakInfo> Tweaks { get; }
    SelfTestProbeResult ReadTweak(SelfTestTweakInfo tweak);
    SelfTestProbeResult CheckGpuApi(SelfTestGpuApi api);
    SelfTestProbeResult CheckGameLibrary();
    SelfTestProbeResult CheckPowerPlan();
}

public sealed record SelfTestOptions
{
    public string ExpectedAgentVersion { get; init; } = AppUpdater.Current.ToString();
    public string AppVersion { get; init; } = AppUpdater.Current.ToString();
    public IReadOnlyList<string> SensitiveTerms { get; init; } = Array.Empty<string>();
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

public sealed record SelfTestCheck(
    string Id,
    string Area,
    string Title,
    SelfTestStatus Status,
    long DurationMs,
    string Detail)
{
    public string Result => SelfTestStatusText.Label(Status);
}

public sealed record SelfTestReport(
    string Mode,
    string AppVersion,
    DateTimeOffset GeneratedAt,
    long DurationMs,
    IReadOnlyList<SelfTestCheck> Checks)
{
    public const string FileName = "autoteste.json";
    public const string TextFileName = "autoteste.txt";

    public int Total => Checks.Count;
    public int OkCount => Checks.Count(c => c.Status == SelfTestStatus.Ok);
    public int FailedCount => Checks.Count(c => c.Status == SelfTestStatus.Failed);
    public int UnavailableCount => Checks.Count(c => c.Status == SelfTestStatus.Unavailable);
    public int SkippedCount => Checks.Count(c => c.Status == SelfTestStatus.Skipped);
    public bool Passed => FailedCount == 0;

    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteString("modo", Mode);
            writer.WriteString("versao", AppVersion);
            writer.WriteString("geradoEm", GeneratedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteNumber("duracaoMs", DurationMs);
            writer.WriteStartObject("resumo");
            writer.WriteNumber("total", Total);
            writer.WriteNumber("ok", OkCount);
            writer.WriteNumber("falhou", FailedCount);
            writer.WriteNumber("indisponivel", UnavailableCount);
            writer.WriteNumber("ignorado", SkippedCount);
            writer.WriteBoolean("aprovado", Passed);
            writer.WriteEndObject();
            writer.WriteStartArray("verificacoes");
            foreach (var check in Checks)
            {
                writer.WriteStartObject();
                writer.WriteString("id", check.Id);
                writer.WriteString("area", check.Area);
                writer.WriteString("titulo", check.Title);
                writer.WriteString("resultado", SelfTestStatusText.Label(check.Status));
                writer.WriteNumber("duracaoMs", check.DurationMs);
                writer.WriteString("detalhe", check.Detail);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Autoteste — modo leitura");
        sb.AppendLine($"Gerado em: {GeneratedAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC");
        sb.AppendLine($"Versão: {AppVersion}");
        sb.AppendLine($"Duração: {DurationMs} ms");
        sb.AppendLine($"Resumo: {Total} verificações · {OkCount} ok · {FailedCount} falhou · {UnavailableCount} indisponível · {SkippedCount} ignorado");
        sb.AppendLine(Passed ? "Resultado: sem falhas." : $"Resultado: {FailedCount} falha(s).");
        foreach (var check in Checks)
            sb.AppendLine($"[{SelfTestStatusText.Label(check.Status)}] {check.Area} · {check.Title} ({check.DurationMs} ms): {check.Detail}");
        return sb.ToString().TrimEnd();
    }

    public void SaveJson(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(path, ToJson(), new UTF8Encoding(false));
    }

    public void SaveText(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(path, ToText(), new UTF8Encoding(false));
    }
}

public static class SelfTest
{
    public const string ReadMode = "leitura";

    public static SelfTestReport RunRead(ISelfTestProvider provider, SelfTestOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        options ??= new SelfTestOptions();
        var time = options.TimeProvider;
        var sanitizer = new SelfTestSanitizer(options.SensitiveTerms);
        var checks = new List<SelfTestCheck>();
        long totalStart = time.GetTimestamp();

        checks.Add(RunProbe("sensores.cpu", "Sensores", "Sensores da CPU", () => provider.ReadSensors().Cpu, time, sanitizer));
        checks.Add(RunProbe("sensores.gpu", "Sensores", "Sensores da GPU", () => provider.ReadSensors().Gpu, time, sanitizer));
        checks.Add(RunProbe("sensores.placa_mae", "Sensores", "Sensores da placa-mãe", () => provider.ReadSensors().Motherboard, time, sanitizer));
        checks.Add(RunProbe("sensores.pawnio", "Sensores", "Driver PawnIO", () => provider.ReadSensors().PawnIo, time, sanitizer));

        SelfTestAgentResult? agentResult = null;
        checks.Add(RunProbe("agente.responde", "Agente", "Agente responde", () =>
        {
            var agent = provider.ReadAgent();
            agentResult = agent;
            return agent.Responds;
        }, time, sanitizer));
        checks.Add(RunProbe("agente.versao", "Agente", "Versão do agente",
            () => CheckAgentVersion(agentResult, options.ExpectedAgentVersion), time, sanitizer));

        checks.Add(RunProbe("frames.etw", "Frames", "Sessão ETW de frames", provider.CheckFrameEtw, time, sanitizer));
        checks.Add(RunProbe("presentmon.sha256", "PresentMon", "PresentMon salvo confere com o SHA-256", provider.CheckPresentMon, time, sanitizer));
        checks.Add(RunProbe("cofre.abre_decifra", "Cofre", "Cofre abre e decifra", provider.CheckVault, time, sanitizer));

        IReadOnlyList<SelfTestTweakInfo> tweaks;
        long listStart = time.GetTimestamp();
        try
        {
            tweaks = provider.Tweaks ?? Array.Empty<SelfTestTweakInfo>();
        }
        catch (Exception ex)
        {
            checks.Add(new SelfTestCheck(
                "ajustes.lista", "Ajustes", "Lista de ajustes", SelfTestStatus.Failed,
                ElapsedMs(time, listStart), sanitizer.Clean(FriendlyError.Of(ex))));
            tweaks = Array.Empty<SelfTestTweakInfo>();
        }

        foreach (var item in tweaks)
        {
            var tweak = item;
            string id = string.IsNullOrWhiteSpace(tweak.Id) ? "sem-id" : tweak.Id;
            string title = string.IsNullOrWhiteSpace(tweak.Title) ? $"Ajuste {id}" : tweak.Title;
            checks.Add(RunProbe("ajuste." + id, "Ajustes", title, () => provider.ReadTweak(tweak), time, sanitizer));
        }

        checks.Add(RunProbe("gpu.adlx", "Drivers de vídeo", "ADLX (AMD)",
            () => provider.CheckGpuApi(SelfTestGpuApi.Adlx), time, sanitizer));
        checks.Add(RunProbe("gpu.nvml", "Drivers de vídeo", "NVML (NVIDIA)",
            () => provider.CheckGpuApi(SelfTestGpuApi.Nvml), time, sanitizer));
        checks.Add(RunProbe("gpu.nvapi", "Drivers de vídeo", "NVAPI (NVIDIA)",
            () => provider.CheckGpuApi(SelfTestGpuApi.Nvapi), time, sanitizer));
        checks.Add(RunProbe("jogos.biblioteca", "Jogos", "Biblioteca de jogos", provider.CheckGameLibrary, time, sanitizer));
        checks.Add(RunProbe("energia.plano", "Energia", "Plano de energia", provider.CheckPowerPlan, time, sanitizer));

        return new SelfTestReport(
            ReadMode,
            options.AppVersion,
            time.GetUtcNow(),
            ElapsedMs(time, totalStart),
            checks);
    }

    public static SelfTestProbeResult CheckAgentVersion(SelfTestAgentResult? agent, string? expectedVersion)
    {
        if (agent is null || agent.Responds is null || agent.Responds.Status != SelfTestStatus.Ok)
            return SelfTestProbeResult.Skipped("Agente não respondeu: versão não conferida.");
        string actual = (agent.Version ?? "").Trim();
        string expected = (expectedVersion ?? "").Trim();
        if (actual.Length == 0) return SelfTestProbeResult.Failed("Agente respondeu sem informar a versão.");
        if (expected.Length > 0 && !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            return SelfTestProbeResult.Failed($"Versão do agente {actual}, esperada {expected}.");
        return SelfTestProbeResult.Ok($"Agente na versão {actual}.");
    }

    private static SelfTestCheck RunProbe(
        string id,
        string area,
        string title,
        Func<SelfTestProbeResult> probe,
        TimeProvider time,
        SelfTestSanitizer sanitizer)
    {
        long started = time.GetTimestamp();
        SelfTestProbeResult result;
        try
        {
            result = probe() ?? SelfTestProbeResult.Failed("O provedor não retornou resultado.");
        }
        catch (Exception ex)
        {
            result = SelfTestProbeResult.Failed(FriendlyError.Of(ex));
        }
        long durationMs = ElapsedMs(time, started);
        return new SelfTestCheck(
            id,
            sanitizer.Clean(area),
            sanitizer.Clean(title),
            result.Status,
            durationMs,
            sanitizer.Clean(result.Detail));
    }

    private static long ElapsedMs(TimeProvider time, long started)
    {
        double ms = time.GetElapsedTime(started).TotalMilliseconds;
        if (double.IsNaN(ms) || double.IsInfinity(ms) || ms < 0) return 0;
        return (long)Math.Round(ms, MidpointRounding.AwayFromZero);
    }
}

internal sealed class SelfTestSanitizer
{
    private static readonly Regex UserPathPattern = new(
        @"(?i)(?:\\\\\?\\)?[A-Za-z]:[\\/]Users[\\/][^\\/\s""'<>|]+(?:[\\/][^\s""'<>|]*)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ProfileTailPattern = new(
        @"(?i)%PERFIL%(?:[\\/][^\s""'<>|]*)*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string[] _profilePaths;
    private readonly string[] _sensitiveTerms;

    public SelfTestSanitizer(IEnumerable<string>? sensitiveTerms)
    {
        var profiles = new List<string>();
        Add(profiles, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Add(profiles, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        Add(profiles, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        _profilePaths = profiles.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(p => p.Length).ToArray();

        var terms = new List<string>();
        if (sensitiveTerms != null)
            foreach (string term in sensitiveTerms) Add(terms, term);
        _sensitiveTerms = terms.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(t => t.Length).ToArray();
    }

    public string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string value = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        foreach (string path in _profilePaths)
            value = value.Replace(path, "%PERFIL%", StringComparison.OrdinalIgnoreCase);
        value = ProfileTailPattern.Replace(value, "%PERFIL%");
        value = UserPathPattern.Replace(value, "%PERFIL%");
        foreach (string term in _sensitiveTerms)
            value = value.Replace(term, "[removido]", StringComparison.OrdinalIgnoreCase);
        if (value.Length > 400) value = value[..397] + "…";
        return value;
    }

    private static void Add(List<string> list, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        string trimmed = value.Trim();
        if (trimmed.Length > 0) list.Add(trimmed);
    }
}
