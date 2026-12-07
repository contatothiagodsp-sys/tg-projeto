using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace ThgOptimization;

/// <summary>
/// Baixa o SDK oficial da Corsair (github.com/CorsairOfficial/cue-sdk, última release) e extrai SOMENTE o iCUESDK.x64_2019.dll
/// para a pasta protegida do tHg. Só roda quando o usuário confirma. A assinatura digital da DLL é verificada pelo Windows:
/// sem assinatura, assinatura inválida ou de outro fabricante apaga o arquivo e cancela.
/// </summary>
public static class CorsairSdkInstaller
{
    private const string Repo = "CorsairOfficial/cue-sdk";
    private const string DllName = "iCUESDK.x64_2019.dll";

    public static string TargetPath => Path.Combine(AppSettings.Folder, DllName);

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = Infrastructure.ResilientHttpHandler.CreateClient(TimeSpan.FromMinutes(5));
        c.DefaultRequestHeaders.UserAgent.ParseAdd("tHgOptimization");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>Baixa, extrai e confere a DLL. Devolve um resumo para mostrar na tela; lança exceção com a explicação se falhar.</summary>
    public static async Task<string> InstallAsync(Action<string> progress, CancellationToken ct = default)
    {
        progress("Consultando a última versão do SDK no GitHub…");
        using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct));
        var root = doc.RootElement;
        string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "?" : "?";

        // Candidatos: anexos .zip da release (preferindo os que citam o SDK) e, por último, o código-fonte da versão.
        var urls = new List<(string Name, string Url)>();
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var a in assets.EnumerateArray())
            {
                string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                string url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && AppUpdater.IsGitHub(url)) urls.Add((name, url));
            }
        urls = urls.OrderByDescending(x => x.Name.Contains("sdk", StringComparison.OrdinalIgnoreCase)).ToList();
        if (root.TryGetProperty("zipball_url", out var z) && z.GetString() is string zip && AppUpdater.IsGitHub(zip))
            urls.Add(("código-fonte " + tag, zip));
        if (urls.Count == 0) throw new InvalidOperationException("A release não tem nenhum arquivo .zip para baixar.");

        string tmpDir = Path.Combine(SecureFolder.Get("tmp"), "cue-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            foreach (var (name, url) in urls)
            {
                string zipPath = Path.Combine(tmpDir, "sdk.zip");
                progress($"Baixando {name}…");
                using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    resp.EnsureSuccessStatusCode();
                    if (resp.RequestMessage?.RequestUri is { } final && !AppUpdater.IsGitHub(final.AbsoluteUri))
                        throw new InvalidOperationException("O download do SDK foi redirecionado para fora do GitHub: recusado por segurança.");
                    const long MaxSdkBytes = 64L * 1024 * 1024;
                    long total = resp.Content.Headers.ContentLength ?? 0;
                    if (total > MaxSdkBytes) throw new InvalidOperationException("O pacote do SDK é maior que o limite esperado (64 MB).");
                    await using var src = await resp.Content.ReadAsStreamAsync(ct);
                    await using var dst = File.Create(zipPath);
                    var buf = new byte[81920];
                    long done = 0; int n; long lastReport = 0;
                    while ((n = await src.ReadAsync(buf, ct)) > 0)
                    {
                        done += n;
                        if (done > MaxSdkBytes) throw new InvalidOperationException("O pacote do SDK excedeu 64 MB durante o download.");
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        if (done - lastReport > 1_000_000)
                        {
                            lastReport = done;
                            progress(total > 0 ? $"Baixando {name}… {done / 1_048_576.0:0.0} de {total / 1_048_576.0:0.0} MB" : $"Baixando {name}… {done / 1_048_576.0:0.0} MB");
                        }
                    }
                }

                string? extracted = ExtractDll(zipPath, tmpDir);
                if (extracted == null) continue; // não está neste pacote: tenta o próximo

                // Verifica a assinatura ANTES de substituir a cópia em produção na pasta protegida.
                progress("Verificando a assinatura digital…");
                string verdict;
                try { verdict = Verify(extracted); }
                catch (Exception ex)
                {
                    try { File.Delete(extracted); } catch { }
                    throw new InvalidOperationException(ex.Message + " O arquivo foi descartado.", ex);
                }
                Directory.CreateDirectory(AppSettings.Folder);
                File.Move(extracted, TargetPath, overwrite: true);
                return $"SDK {tag} instalado em {TargetPath}. {verdict}";
            }
            throw new InvalidOperationException($"Não achei o {DllName} dentro da última release ({tag}). Baixe o SDK manualmente em github.com/{Repo}/releases.");
        }
        finally { try { Directory.Delete(tmpDir, true); } catch { } }
    }

    private static string? ExtractDll(string zipPath, string tmpDir)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.Entries
            .Where(e => string.Equals(e.Name, DllName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.FullName.Contains("x64", StringComparison.OrdinalIgnoreCase) && e.FullName.Contains("redist", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
        if (entry == null) return null;
        string outPath = Path.Combine(tmpDir, DllName);
        entry.ExtractToFile(outPath, true); // só esta DLL é extraída; nenhum outro arquivo do pacote toca o disco
        return outPath;
    }

    /// <summary>Nomes aceitos no certificado: comparados inteiros com O= e CN=, nunca por trecho.</summary>
    private static readonly string[] Publishers = { "Corsair", "Corsair Memory, Inc.", "Corsair Components, Inc." };

    /// <summary>
    /// Confere o arquivo: tem de ser uma DLL com assinatura Authenticode válida da Corsair. Lança exceção em qualquer outro
    /// caso; quem chama decide o que fazer com o arquivo. O tHg roda como administrador: carregar uma DLL que não passou
    /// por aqui daria a ela o mesmo privilégio.
    /// </summary>
    internal static string Verify(string path)
    {
        var fi = new FileInfo(path);
        if (fi.Length < 100_000) throw new InvalidOperationException("O arquivo é pequeno demais para ser a DLL do SDK.");
        using (var fs = File.OpenRead(path))
            if (fs.ReadByte() != 'M' || fs.ReadByte() != 'Z') throw new InvalidOperationException("O arquivo não é uma DLL do Windows.");

        int trust = WinVerifyTrustFile(path);
        if (trust == unchecked((int)0x800B0100)) throw new InvalidOperationException("A DLL não tem assinatura digital.");
        if (trust != 0) throw new InvalidOperationException($"A assinatura digital da DLL é inválida (0x{trust:X8}).");

        string signer = "";
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = X509Certificate.CreateFromSignedFile(path);
            using var cert2 = new X509Certificate2(cert);
            signer = cert2.Subject;
#pragma warning restore SYSLIB0057
        }
        catch { }
        if (!DriverManager.PublisherMatches(signer, Publishers))
            throw new InvalidOperationException($"A DLL está assinada por outro fabricante ({signer}).");
        return "Assinatura digital da Corsair válida.";
    }

    // ---- WinVerifyTrust (verificação de assinatura Authenticode feita pelo próprio Windows) ----
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, ref WINTRUST_DATA pWVTData);

    internal static int WinVerifyTrustFile(string path) => WinVerifyTrustFile(path, cacheOnlyRevocation: false);

    internal static int WinVerifyTrustFile(string path, bool cacheOnlyRevocation)
    {
        const int CertERevocationFailure = unchecked((int)0x800B010E);
        const uint WtdRevokeWholeChain = 1;
        const uint WtdRevocationCheckChain = 0x40;
        const uint WtdLifetimeSigningFlag = 0x800;
        const uint WtdCacheOnlyUrlRetrieval = 0x1000;

        int Invoke(uint flags)
        {
            var file = new WINTRUST_FILE_INFO { pcwszFilePath = path };
            file.cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>();
            IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            try
            {
                Marshal.StructureToPtr(file, pFile, false);
                var data = new WINTRUST_DATA
                {
                    dwUIChoice = 2,                     // WTD_UI_NONE
                    fdwRevocationChecks = WtdRevokeWholeChain,
                    dwUnionChoice = 1,                  // WTD_CHOICE_FILE
                    pFile = pFile,
                    dwStateAction = 1,                  // WTD_STATEACTION_VERIFY
                    dwProvFlags = flags,
                };
                data.cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>();
                var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
                try { return WinVerifyTrust(new IntPtr(-1), action, ref data); }
                finally
                {
                    data.dwStateAction = 2; // WTD_STATEACTION_CLOSE
                    WinVerifyTrust(new IntPtr(-1), action, ref data);
                }
            }
            finally
            {
                Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
                Marshal.FreeHGlobal(pFile);
            }
        }

        uint baseFlags = WtdRevocationCheckChain | WtdLifetimeSigningFlag | (cacheOnlyRevocation ? WtdCacheOnlyUrlRetrieval : 0u);
        int hr = Invoke(baseFlags);
        // Sem acesso à CRL/OCSP online: tenta só com cache local antes de devolver erro técnico, sem jamais ignorar certificado revogado (0x800B010C).
        if (!cacheOnlyRevocation && hr == CertERevocationFailure)
            hr = Invoke(baseFlags | WtdCacheOnlyUrlRetrieval);
        return hr;
    }
}
