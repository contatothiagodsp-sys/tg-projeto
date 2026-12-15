using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace ThgOptimization;

/// <summary>
/// Baixa a versão portátil oficial do OpenRGB (codeberg.org/OpenRGB/OpenRGB, última release) e extrai em
/// %LocalAppData%\Programs\OpenRGB, sem administrador e sem abrir o navegador. O .exe do OpenRGB não tem assinatura
/// digital: a garantia é a origem (só aceita arquivos do Codeberg oficial, por HTTPS).
/// </summary>
public static class OpenRgbInstaller
{
    private const string Api = "https://codeberg.org/api/v1/repos/OpenRGB/OpenRGB/releases/latest";
    // Se a API não responder: release 1.1 (outubro de 2026), a mais nova conhecida quando este código foi escrito.
    private const string FallbackUrl = "https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.1/OpenRGB_1.1_Windows_64_8e16de2.zip";

    public static string TargetDir => Path.Combine(SecureFolder.Get("OpenRGB"), "app");

    internal static string? FindInstalledExe()
    {
        try
        {
            var dirs = new[]
            {
                TargetDir,
                AppContext.BaseDirectory,
                Path.Combine(AppContext.BaseDirectory, "OpenRGB"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenRGB"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "OpenRGB"),
            };
            foreach (var d in dirs)
            {
                if (!Directory.Exists(d) || DduCleaner.PassesThroughReparse(d)) continue;
                string exe = Path.Combine(d, "OpenRGB.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("openrgbinstaller", swallowed); }
        return null;
    }
    private const long MaxDownloadBytes = 64L * 1024 * 1024;

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = Infrastructure.ResilientHttpHandler.CreateClient(TimeSpan.FromMinutes(5));
        c.DefaultRequestHeaders.UserAgent.ParseAdd("tHgOptimization");
        return c;
    }

    /// <summary>
    /// Só o repositório oficial no Codeberg: as releases dele e os anexos para onde o Codeberg redireciona o download.
    /// Antes valia qualquer repositório do github.com ou do gitlab.com, o que permitiria servir um "OpenRGB" de qualquer pessoa.
    /// </summary>
    internal static bool IsTrustedHost(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort
        && string.IsNullOrEmpty(u.UserInfo)
        && u.Host.Equals("codeberg.org", StringComparison.OrdinalIgnoreCase)
        && (u.AbsolutePath.StartsWith("/OpenRGB/OpenRGB/releases/download/", StringComparison.OrdinalIgnoreCase)
            || u.AbsolutePath.StartsWith("/attachments/", StringComparison.OrdinalIgnoreCase));

    /// <summary>Baixa e instala. Devolve o caminho do OpenRGB.exe; lança exceção com a explicação se falhar.</summary>
    public static async Task<string> InstallAsync(Action<string> progress, CancellationToken ct = default)
    {
        progress("Consultando a última versão do OpenRGB…");
        string name = Path.GetFileName(FallbackUrl), url = FallbackUrl;
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(Api, ct));
            if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                foreach (var a in assets.EnumerateArray())
                {
                    string n = a.TryGetProperty("name", out var x) ? x.GetString() ?? "" : "";
                    string u = a.TryGetProperty("browser_download_url", out var y) ? y.GetString() ?? "" : "";
                    if (n.Contains("Windows_64", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && IsTrustedHost(u))
                    { name = n; url = u; break; }
                }
        }
        catch (Exception) when (!ct.IsCancellationRequested) { } // sem API: usa a release conhecida

        string tmpDir = Path.Combine(SecureFolder.Get("tmp"), "orgb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            string zipPath = Path.Combine(tmpDir, "openrgb.zip");
            progress($"Baixando {name}…");
            using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                if (resp.RequestMessage?.RequestUri is { } finalUri && !IsTrustedHost(finalUri.AbsoluteUri))
                    throw new InvalidOperationException("Download redirecionado para servidor não confiável.");
                long total = resp.Content.Headers.ContentLength ?? 0;
                if (total > MaxDownloadBytes) throw new InvalidOperationException("Pacote do OpenRGB acima do limite de segurança (64 MB).");
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(zipPath);
                var buf = new byte[81920];
                long done = 0, lastReport = 0; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    done += n;
                    if (done > MaxDownloadBytes) throw new InvalidOperationException("Pacote do OpenRGB ultrapassou o limite de segurança (64 MB).");
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    if (total > 0 && done - lastReport > 1_000_000)
                    {
                        lastReport = done;
                        progress($"Baixando o OpenRGB… {done / 1_048_576.0:0.0} de {total / 1_048_576.0:0.0} MB");
                    }
                    else if (total == 0 && done - lastReport > 1_000_000)
                    {
                        lastReport = done;
                        progress($"Baixando o OpenRGB… {done / 1_048_576.0:0.0} MB");
                    }
                }
            }

            progress("Verificando integridade do pacote…");
            // O pacote reserva (API fora do ar) não passou por nenhuma consulta: sem o .sha256 publicado, não instala.
            await VerifyOptionalReleaseSha256Async(url, zipPath, name, ct, required: url == FallbackUrl);

            progress("Instalando o OpenRGB…");
            // Extrai dentro da pasta protegida pelo ACL do sistema (SecureFolder).
            string staging = TargetDir + ".novo";
            if (Directory.Exists(staging) && !DduCleaner.PassesThroughReparse(staging)) Directory.Delete(staging, true);
            Extract(zipPath, staging);
            string exe = Path.Combine(staging, "OpenRGB.exe");
            if (!File.Exists(exe) || DduCleaner.PassesThroughReparse(exe)) throw new InvalidOperationException("O pacote baixado não tem um OpenRGB.exe válido.");
            using (var fs = File.OpenRead(exe))
                if (fs.Length < 1_000_000 || fs.ReadByte() != 'M' || fs.ReadByte() != 'Z') throw new InvalidOperationException("O OpenRGB.exe baixado não é um programa válido.");

            if (Directory.Exists(TargetDir) && !DduCleaner.PassesThroughReparse(TargetDir)) Directory.Delete(TargetDir, true);
            Directory.Move(staging, TargetDir);
            return Path.Combine(TargetDir, "OpenRGB.exe");
        }
        finally
        {
            try { if (Directory.Exists(tmpDir) && !DduCleaner.PassesThroughReparse(tmpDir)) Directory.Delete(tmpDir, true); } catch { /* limpeza de melhor esforço: o arquivo ou pasta pode já ter sumido */ }
            try { if (Directory.Exists(TargetDir + ".novo") && !DduCleaner.PassesThroughReparse(TargetDir + ".novo")) Directory.Delete(TargetDir + ".novo", true); } catch { /* limpeza de melhor esforço: o arquivo ou pasta pode já ter sumido */ }
        }
    }

    /// <summary>
    /// O .sha256 publicado ao lado do pacote, quando existe. Só a ausência (404) deixa seguir sem ele. Erro de rede ou de
    /// servidor recusa: antes, uma falha de rede na consulta fazia o pacote ser instalado sem conferência nenhuma.
    /// </summary>
    private static async Task VerifyOptionalReleaseSha256Async(string zipUrl, string zipPath, string assetName, CancellationToken ct, bool required = false)
    {
        string shaUrl = zipUrl + ".sha256";
        HttpResponseMessage resp;
        try { resp = await Http.GetAsync(shaUrl, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new InvalidDataException($"Não foi possível consultar o SHA-256 de {assetName}; a instalação foi cancelada por segurança.", ex);
        }
        using (resp)
        {
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                if (required)
                    throw new InvalidDataException("O Codeberg não respondeu com a versão mais nova do OpenRGB e o pacote reserva não tem SHA-256 publicado: " +
                                                   "a instalação foi cancelada por segurança. Tente de novo mais tarde ou instale pelo site do OpenRGB.");
                return;
            }
            if (!resp.IsSuccessStatusCode)
                throw new InvalidDataException($"Falha ao consultar SHA-256 de {assetName} (HTTP {(int)resp.StatusCode}).");
            if (resp.RequestMessage?.RequestUri is { } finalUri && !IsTrustedHost(finalUri.AbsoluteUri))
                throw new InvalidDataException($"O SHA-256 de {assetName} veio de um servidor não confiável.");
            string body = (await resp.Content.ReadAsStringAsync(ct)).Trim();
            string expected = body.Split(' ', '\t', '\r', '\n')[0];
            if (!Infrastructure.BinaryTrust.IsSha256Hex(expected))
                throw new InvalidDataException($"Formato de SHA-256 inválido para {assetName}: arquivo rejeitado por segurança.");
            string actual = Infrastructure.BinaryTrust.Sha256(zipPath);
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Falha na verificação SHA-256 de {assetName}: arquivo rejeitado por segurança.");
        }
    }

    /// <summary>Extrai tirando a pasta raiz do pacote ("OpenRGB Windows 64-bit\"), sem deixar nada sair do destino.</summary>
    private static void Extract(string zipPath, string dest)
    {
        const int maxEntries = 2048;
        const long maxEntryBytes = 64L * 1024 * 1024;
        const long maxTotalBytes = 256L * 1024 * 1024;

        using var zip = ZipFile.OpenRead(zipPath);
        var files = zip.Entries.Where(e => e.Name.Length > 0).ToList();
        if (files.Count > maxEntries)
            throw new InvalidDataException("Pacote do OpenRGB contém entradas em excesso.");
        string prefix = "";
        var exeEntry = files.FirstOrDefault(e => e.Name.Equals("OpenRGB.exe", StringComparison.OrdinalIgnoreCase));
        if (exeEntry != null) prefix = exeEntry.FullName[..^exeEntry.Name.Length];

        string root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
        long totalWritten = 0;
        byte[] buf = new byte[81920];
        foreach (var e in files)
        {
            if (!e.FullName.StartsWith(prefix, StringComparison.Ordinal)) continue;
            string rel = e.FullName[prefix.Length..];
            if (Path.IsPathRooted(rel))
                throw new InvalidDataException("Entrada do ZIP com caminho absoluto recusada.");
            string outPath = Path.GetFullPath(Path.Combine(dest, rel));
            if (!outPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Entrada do ZIP fora da pasta de destino (Zip Slip) recusada.");
            if (e.Length > maxEntryBytes)
                throw new InvalidDataException("Entrada do ZIP excede o limite individual de tamanho.");
            string parentDir = Path.GetDirectoryName(outPath)!;
            Directory.CreateDirectory(parentDir);
            if (DduCleaner.PassesThroughReparse(parentDir))
                throw new InvalidDataException("Pasta de extração atravessa um reparse point.");
            using var src = e.Open();
            using var dst = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None);
            long entryWritten = 0;
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                entryWritten += n;
                totalWritten += n;
                if (entryWritten > maxEntryBytes || totalWritten > maxTotalBytes)
                    throw new InvalidDataException("Conteúdo descompactado do OpenRGB excede o limite de segurança.");
                dst.Write(buf, 0, n);
            }
        }
    }
}
