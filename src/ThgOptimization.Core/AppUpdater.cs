using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ThgOptimization;

/// <param name="ApiUrl">Endereço do arquivo pela API do GitHub: único por arquivo, não sofre com o cache do endereço público.</param>
public sealed record UpdateInfo(Version Version, string Url, string? Sha256, long Size, string Notes, string? ApiUrl = null);

/// <summary>
/// Atualização pelo GitHub Releases: a release "latest" (gerada pelo GitHub Actions a cada envio) traz o instalador e a
/// versão no título. O instalador é baixado, conferido pelo SHA-256 que o próprio GitHub publica e executado em modo
/// silencioso: ele fecha o app, troca os arquivos e abre a versão nova. As configurações ficam.
/// O repositório vem do build (-p:UpdateRepo=dono/repo); builds locais não têm, e a busca fica desligada.
/// </summary>
public static partial class AppUpdater
{
    public static string? Repo =>
        typeof(AppUpdater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateRepo")?.Value is { Length: > 2 } r ? r : null;

    public static Version Current
    {
        get
        {
            var v = typeof(AppUpdater).Assembly.GetName().Version ?? new Version(1, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    internal static string ActionLabel(Version target) => $"Atualizar para a versão {target}";

    internal static string AvailableLabel(Version target) => $"Atualização {target} disponível";

    internal static string AvailableMessage(Version target) => $"A versão {target} está disponível.";

    private static HttpClient Client()
    {
        var c = Infrastructure.ResilientHttpHandler.CreateClient(TimeSpan.FromSeconds(30));
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"tHgOptimization/{Current}");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>Tag fixa da versão de teste: o publicar.yml a recria a cada push no branch beta, marcada como pre-release.</summary>
    public const string BetaTag = "beta";

    /// <summary>
    /// Versão nova disponível, ou null (sem internet, sem repositório, ou já está na mais nova). No canal beta vale a maior
    /// entre a "latest" e a pre-release "beta": quem testa a beta volta para a estável assim que ela passar à frente.
    /// O endpoint releases/latest do GitHub nunca devolve pre-release, então o canal estável não vê a beta.
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default, bool beta = false)
    {
        if (Repo is not string repo) return null;
        using var http = Client();
        var stable = Parse(await http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest", ct));
        UpdateInfo? test = null;
        if (beta)
        {
            try
            {
                using var resp = await http.GetAsync($"https://api.github.com/repos/{repo}/releases/tags/{BetaTag}", ct);
                if (resp.IsSuccessStatusCode) test = Parse(await resp.Content.ReadAsStringAsync(ct), requirePrerelease: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Infrastructure.AppLog.Warn("atualização", ex); }
        }
        return Pick(stable, test, Current);
    }

    /// <summary>Oferta de atualização associada ao canal consultado e à geração que a produziu.</summary>
    public sealed record UpdateOffer(UpdateInfo Info, bool Beta, int Generation);

    /// <summary>Resultado de uma consulta: <see cref="Superseded"/> quando a resposta perdeu a validade antes de chegar.</summary>
    public readonly record struct UpdateCheckResult(bool Superseded, UpdateOffer? Offer);

    /// <summary>
    /// Guarda a oferta de atualização amarrada ao canal e à geração da consulta: trocar de canal invalida a oferta,
    /// resposta atrasada de outra geração é descartada e só a oferta do canal atual pode ser reapresentada.
    /// </summary>
    public sealed class UpdateCheckSession
    {
        private readonly Func<bool, CancellationToken, Task<UpdateInfo?>> _check;
        private int _generation;
        private bool _beta;
        private UpdateOffer? _offer;

        public UpdateCheckSession(Func<bool, CancellationToken, Task<UpdateInfo?>> check) => _check = check;

        public UpdateOffer? Offer => _offer;

        /// <summary>Troca o canal e descarta a oferta anterior.</summary>
        public void SetChannel(bool beta)
        {
            if (_beta == beta) return;
            _beta = beta;
            Invalidate();
        }

        /// <summary>Descarta a oferta e toma por superadas as consultas em andamento.</summary>
        public void Invalidate()
        {
            _generation++;
            _offer = null;
        }

        /// <summary>Oferta guardada, somente se for do canal pedido e da geração atual.</summary>
        public UpdateOffer? CompatibleOffer(bool beta) =>
            _offer is { } offer && offer.Beta == beta && beta == _beta && offer.Generation == _generation ? offer : null;

        /// <summary>
        /// Consulta o canal atual. Se o canal trocar ou outra consulta começar antes da resposta, devolve
        /// <see cref="UpdateCheckResult.Superseded"/> sem guardar a oferta antiga.
        /// </summary>
        public async Task<UpdateCheckResult> RefreshAsync(CancellationToken ct = default)
        {
            int generation = ++_generation;
            bool beta = _beta;
            var info = await _check(beta, ct);
            if (generation != _generation || beta != _beta) return new UpdateCheckResult(true, null);
            _offer = info == null ? null : new UpdateOffer(info, beta, generation);
            return new UpdateCheckResult(false, _offer);
        }
    }

    /// <summary>A maior versão acima da atual entre a estável e a beta, ou null.</summary>
    internal static UpdateInfo? Pick(UpdateInfo? stable, UpdateInfo? beta, Version current)
    {
        var best = beta != null && (stable == null || beta.Version > stable.Version) ? beta : stable;
        return best != null && best.Version > current ? best : null;
    }

    /// <summary>Lê uma release da API do GitHub. Null se não tem instalador com SHA-256 publicado no próprio GitHub.</summary>
    internal static UpdateInfo? Parse(string json, bool requirePrerelease = false)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (requirePrerelease && !(root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)) return null;
        string title = root.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        if (ParseVersion(tag, title) is not Version version) return null;

        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            string name = a.GetProperty("name").GetString() ?? "";
            if (!SetupExeRegex().IsMatch(name)) continue;
            string? sha = a.TryGetProperty("digest", out var d) && d.GetString() is string dg && dg.StartsWith("sha256:") ? dg[7..] : null;
            string url = a.GetProperty("browser_download_url").GetString() ?? "";
            // Só HTTPS do próprio GitHub, e só com o SHA-256 publicado pelo GitHub para conferir o arquivo.
            if (sha == null || !IsGitHub(url)) return null;
            string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            string? api = a.TryGetProperty("url", out var au) ? au.GetString() : null;
            return new UpdateInfo(version, url, sha, a.GetProperty("size").GetInt64(), notes, api);
        }
        return null;
    }

    [GeneratedRegex(@"^tHgOptimization-Setup.*\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex SetupExeRegex();

    [GeneratedRegex(@"\d+\.\d+\.\d+")]
    private static partial Regex SemVerRegex();

    /// <summary>
    /// Versão da release: a tag manda (v1.2.3); o título só conta quando ela não traz versão (a tag "latest").
    /// No título vale o último número: o publicar.yml pode pôr antes dele o número de transição, que só as versões até a 1.7.37 leem.
    /// </summary>
    internal static Version? ParseVersion(string tag, string title)
    {
        var m = SemVerRegex().Match(tag);
        if (!m.Success) m = SemVerRegex().Matches(title).LastOrDefault() ?? Match.Empty;
        return m.Success && Version.TryParse(m.Value, out var v) ? v : null;
    }

    public static bool IsGitHub(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        (u.Host == "github.com" || u.Host == "api.github.com" || u.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>Teto de segurança para o instalador quando o GitHub não informa o tamanho (o real fica perto de 100 MB).</summary>
    internal const long MaxInstallerBytes = 1L << 30;

    /// <summary>Quantos bytes o download pode ter: o tamanho publicado, ou o teto quando ele não veio.</summary>
    internal static long DownloadLimit(long publishedSize) => publishedSize > 0 ? Math.Min(publishedSize, MaxInstallerBytes) : MaxInstallerBytes;

    /// <summary>Recusa antes de baixar o que não poderia ser conferido depois: sem SHA-256 válido ou fora do GitHub por HTTPS.</summary>
    internal static void EnsureDownloadable(UpdateInfo u)
    {
        if (!Infrastructure.BinaryTrust.IsSha256Hex(u.Sha256))
            throw new InvalidDataException("A versão nova não tem SHA-256 publicado: atualização recusada por segurança.");
        if (!IsGitHub(u.Url))
            throw new InvalidDataException("O endereço da versão nova não é do GitHub por HTTPS: atualização recusada por segurança.");
    }

    /// <summary>Baixa o instalador (com progresso de 0 a 1) e confere o SHA-256. Devolve o caminho do arquivo.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo u, IProgress<double> progress, CancellationToken ct)
    {
        EnsureDownloadable(u);
        string dir = SecureFolder.Get("update"); // protegida: o instalador não pode ser trocado depois de conferido
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir)) try { File.Delete(old); } catch { /* limpeza de melhor esforço: o arquivo ou pasta pode já ter sumido */ }
        string file = Path.Combine(dir, $"tHgOptimization-Setup-{u.Version}.exe");

        // A release "latest" é recriada a cada versão com o mesmo endereço de download: logo depois de publicar, o cache do
        // GitHub ainda pode entregar o instalador anterior, e o SHA-256 não bate. Primeiro o endereço da API, que é único por
        // arquivo; se ainda assim não bater, mais uma tentativa pelo endereço público com um parâmetro que fura o cache.
        var tries = new List<(string Url, bool Api)>();
        if (u.ApiUrl is string api && IsGitHub(api)) tries.Add((api, true));
        tries.Add((u.Url, false));
        tries.Add((u.Url + (u.Url.Contains('?') ? "&" : "?") + "t=" + DateTime.UtcNow.Ticks, false));
        for (int i = 0; ; i++)
        {
            try
            {
                await DownloadOnceAsync(u, tries[i].Url, tries[i].Api, file, progress, ct);
                return file;
            }
            catch (InvalidDataException ex) when (i < tries.Count - 1 && !ex.Message.Contains("redirecionado", StringComparison.Ordinal))
            {
                Infrastructure.AppLog.Warn("atualização", $"SHA-256 não bateu na tentativa {i + 1} ({(tries[i].Api ? "API" : "público")}); tentando de novo");
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }
    }

    private static async Task DownloadOnceAsync(UpdateInfo u, string url, bool api, string file, IProgress<double> progress, CancellationToken ct)
    {
        try
        {
            using var http = Client();
            http.Timeout = TimeSpan.FromMinutes(10);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };
            if (api) { req.Headers.Accept.Clear(); req.Headers.Accept.ParseAdd("application/octet-stream"); }
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            // O GitHub redireciona o download para o servidor de arquivos dele: o destino final também tem de ser dele, por HTTPS.
            if (resp.RequestMessage?.RequestUri is { } final && !IsGitHub(final.AbsoluteUri))
                throw new InvalidDataException("O download foi redirecionado para fora do GitHub: atualização recusada por segurança.");
            long limit = DownloadLimit(u.Size);
            long total = resp.Content.Headers.ContentLength ?? u.Size;
            if (total > limit) throw new InvalidDataException("O arquivo da versão nova é maior que o publicado: atualização recusada.");
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None))
                await CopyLimitedAsync(src, dst, limit, total, progress, ct);
            await Task.Run(() => Infrastructure.BinaryTrust.VerifyUpdate(file, u.Sha256!), ct);
        }
        catch { try { File.Delete(file); } catch { /* limpeza de melhor esforço: o arquivo ou pasta pode já ter sumido */ } throw; } // download pela metade, cancelado ou reprovado não fica no disco
    }

    /// <summary>Copia até o limite: um servidor que mandasse mais do que o publicado encheria o disco antes da conferência do SHA-256.</summary>
    internal static async Task CopyLimitedAsync(Stream src, Stream dst, long limit, long total, IProgress<double> progress, CancellationToken ct)
    {
        var buf = new byte[81920];
        long done = 0; int read;
        while ((read = await src.ReadAsync(buf, ct)) > 0)
        {
            done += read;
            if (done > limit) throw new InvalidDataException("O arquivo da versão nova é maior que o publicado: atualização recusada.");
            await dst.WriteAsync(buf.AsMemory(0, read), ct);
            if (total > 0) progress.Report(Math.Min(1.0, (double)done / total));
        }
    }

    /// <summary>Registro do instalador ao lado dele: se a versão não trocar, o app aponta este arquivo em vez de ficar em silêncio.</summary>
    public static string InstallLogPath(string installer) => Path.Combine(Path.GetDirectoryName(installer)!, "instalacao.log");

    internal static string InstallerArgs(string log) =>
        $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /UPDATE \"/LOG={log}\"";

    /// <summary>Executa o instalador em silêncio (conferido de novo antes). Ele fecha o tHg, atualiza e abre a versão nova sozinho.</summary>
    public static void RunInstaller(string file, UpdateInfo u)
    {
        if (string.IsNullOrEmpty(u.Sha256)) throw new InvalidDataException("Sem SHA-256 publicado.");
        try
        {
            using var proc = Infrastructure.VerifiedLaunch.Run(
                file,
                (_, canonical) => Infrastructure.BinaryTrust.VerifyUpdate(canonical, u.Sha256),
                canonical => Process.Start(new ProcessStartInfo(canonical, InstallerArgs(InstallLogPath(canonical)))
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(canonical)!,
                }));
        }
        catch (Infrastructure.LaunchRefusedException ex) when (ex.InnerException is InvalidDataException inv)
        {
            throw inv;
        }
    }
}
