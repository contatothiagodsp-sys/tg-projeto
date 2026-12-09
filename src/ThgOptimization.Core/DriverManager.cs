using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Management;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ThgOptimization;

/// <summary>Uma linha do inventário de drivers instalados.</summary>
public sealed class DriverRow
{
    public string Device { get; init; } = "";
    public string Class { get; init; } = "";
    public string Vendor { get; init; } = "";
    public string Version { get; init; } = "";
    public string Date { get; init; } = "";
    public bool Signed { get; init; }
    public string SignedText => Signed ? "assinado" : "sem assinatura";
}

/// <summary>Resultado da consulta de um driver de vídeo.</summary>
public sealed class GpuDriverStatus
{
    public string Vendor { get; set; } = "";       // NVIDIA / AMD / Intel / ""
    public string GpuName { get; set; } = "";
    public string Installed { get; set; } = "";    // versão amigável (ex.: 546.01)
    public string Latest { get; set; } = "";       // vazio se não foi possível consultar
    public string DownloadUrl { get; set; } = "";
    public string SizeText { get; set; } = "";
    public string OfficialPage { get; set; } = "";
    public string Message { get; set; } = "";
    /// <summary>Modelo usado para procurar o driver no site do fabricante (pode diferir do nome mostrado).</summary>
    public string LookupName { get; set; } = "";
    /// <summary>Placa reconhecida pelo ID PCI, sem driver instalado (o Windows usa o vídeo básico).</summary>
    public bool NoDriver { get; set; }
    public bool CanAutoInstall => Vendor is "NVIDIA" or "AMD" && DownloadUrl.Length > 0;
    public bool UpdateAvailable =>
        (NoDriver && Latest.Length > 0)
        || (Latest.Length > 0 && Installed.Length > 0 && CompareVersions(Latest, Installed) > 0);

    public static IEnumerable<GpuDriverStatus> DriversToInstall(IEnumerable<GpuDriverStatus> list) =>
        list.Where(g => g.CanAutoInstall && (g.UpdateAvailable || g.NoDriver
            || (g.Vendor == "AMD" && g.Latest.Length > 0 && !string.Equals(g.Installed, g.Latest, StringComparison.OrdinalIgnoreCase))));

    /// <summary>Comparador semântico multi-segmento (suporta NVIDIA 570.10 &gt; 570.9, AMD 25.3.1 e Intel 32.0.101.6647).</summary>
    public static int CompareVersions(string a, string b)
    {
        static int[] Parse(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return new[] { 0 };
            var parts = s.Trim().Split('.');
            if (parts.Length == 0 || parts.Any(p => !int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
                return new[] { 0 };
            return parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        }
        int[] va = Parse(a), vb = Parse(b);
        int max = Math.Max(va.Length, vb.Length);
        for (int i = 0; i < max; i++)
        {
            int pa = i < va.Length ? va[i] : 0;
            int pb = i < vb.Length ? vb[i] : 0;
            int cmp = pa.CompareTo(pb);
            if (cmp != 0) return cmp;
        }
        return 0;
    }
}

/// <summary>Placa-mãe / fabricante e as páginas oficiais de suporte.</summary>
public sealed class BoardInfo
{
    public string Maker { get; set; } = "";
    public string Model { get; set; } = "";
    public string Bios { get; set; } = "";
    public string Brand { get; set; } = "";   // ASUS / MSI / Gigabyte / outro
    public string SupportUrl { get; set; } = "";
}

/// <summary>Um driver disponível no Windows Update.</summary>
public sealed class WuDriver
{
    public string Title { get; init; } = "";
    public long SizeBytes { get; init; }
    public object? Update { get; init; }
}

/// <summary>
/// Inventário, verificação de versão e instalação de drivers. Só NVIDIA tem API pública de versão e download direto;
/// AMD e os fabricantes de placa-mãe abrem a página oficial já com o modelo detectado. O Windows Update cobre o resto.
/// </summary>
public static class DriverManager
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = Infrastructure.ResilientHttpHandler.CreateClient(TimeSpan.FromMinutes(30));
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) ThgOptimization");
        return c;
    }

    /// <summary>Pasta protegida: ninguém sem administrador troca o instalador entre a verificação da assinatura e a execução.</summary>
    public const string DownloadFolderName = "downloads";
    public static string DownloadFolder => SecureFolder.Get(DownloadFolderName);

    // ------------------------------------------------------------------ WMI

    private static string? Str(ManagementBaseObject o, string p) => o[p]?.ToString()?.Trim();

    private static string WmiDate(string? s)
    {
        try { if (!string.IsNullOrEmpty(s)) return ManagementDateTimeConverter.ToDateTime(s).ToString("dd/MM/yyyy"); } catch { }
        return "—";
    }

    /// <summary>Drivers instalados (sem os genéricos da Microsoft, exceto vídeo, rede e áudio).</summary>
    public static List<DriverRow> Inventory()
    {
        var list = new List<DriverRow>();
        try
        {
            using var s = new ManagementObjectSearcher("SELECT DeviceName, DeviceClass, Manufacturer, DriverVersion, DriverDate, IsSigned FROM Win32_PnPSignedDriver");
            using var col = s.Get();
            foreach (ManagementObject o in col)
            using (o)
            {
                string name = Str(o, "DeviceName") ?? "";
                if (name.Length == 0) continue;
                string cls = Str(o, "DeviceClass") ?? "";
                string maker = Str(o, "Manufacturer") ?? "";
                bool main = cls is "DISPLAY" or "NET" or "MEDIA" or "BLUETOOTH" or "HDC" or "SCSIADAPTER" or "USB" or "SYSTEM";
                if (maker.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) && cls is not ("DISPLAY" or "NET" or "MEDIA")) continue;
                if (!main) continue;
                list.Add(new DriverRow
                {
                    Device = name, Class = cls, Vendor = maker,
                    Version = Str(o, "DriverVersion") ?? "—",
                    Date = WmiDate(Str(o, "DriverDate")),
                    Signed = o["IsSigned"] is bool b && b
                });
            }
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("drivermanager", swallowed); }
        return list.OrderBy(r => r.Class).ThenBy(r => r.Device).ToList();
    }

    /// <summary>"31.0.15.4601" (NVIDIA) vira "546.01".</summary>
    public static string NvidiaFriendly(string wmiVersion)
    {
        var p = wmiVersion.Split('.');
        if (p.Length != 4) return wmiVersion;
        string digits = p[2] + p[3];
        if (digits.Length < 5) return wmiVersion;
        digits = digits[^5..];
        return digits[..3] + "." + digits[3..];
    }

    internal static string? ReadAmdAdrenalinVersion()
    {
        try
        {
            using var cn = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\AMD\CN");
            if (cn?.GetValue("ReleaseVersion") is string rv && !string.IsNullOrWhiteSpace(rv))
                return rv.Trim();
            using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls != null)
            {
                foreach (var sub in cls.GetSubKeyNames())
                {
                    if (!sub.All(char.IsDigit)) continue;
                    using var k = cls.OpenSubKey(sub);
                    if (k?.GetValue("RadeonSoftwareVersion") is string rs && !string.IsNullOrWhiteSpace(rs))
                        return rs.Trim();
                }
            }
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("drivermanager", swallowed); }
        return null;
    }

    // ------------------------------------------------------------------ GPU

    public static List<GpuDriverStatus> ReadGpus()
    {
        var list = new List<GpuDriverStatus>();
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name, DriverVersion, AdapterCompatibility, PNPDeviceID FROM Win32_VideoController");
            using var col = s.Get();
            foreach (ManagementObject o in col)
            using (o)
            {
                string name = Str(o, "Name") ?? "";
                string ver = Str(o, "DriverVersion") ?? "";
                // Sem driver (ex.: logo depois da DDU) o Windows chama a placa de "Adaptador de Vídeo Básico da Microsoft":
                // reconhece pelo ID PCI, que continua o mesmo.
                string? lookup = null;
                var pci = Regex.Match(Str(o, "PNPDeviceID") ?? "", @"VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})(?:.*?REV_([0-9A-F]{2}))?", RegexOptions.IgnoreCase);
                bool basic = name.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) || name.Contains("Basic", StringComparison.OrdinalIgnoreCase)
                             || name.Contains("Básico", StringComparison.OrdinalIgnoreCase);
                if (basic)
                {
                    if (!pci.Success) continue; // adaptador virtual, sem placa por trás
                    string ven = pci.Groups[1].Value.ToUpperInvariant(), dev = pci.Groups[2].Value.ToUpperInvariant();
                    var known = GpuSpecDb.ByPciId(ven, dev, pci.Groups[3].Value);
                    name = known?.Display ?? ven switch
                    {
                        "10DE" => $"NVIDIA (ID {dev})", "1002" => $"AMD Radeon (ID {dev})", "8086" => $"Intel (ID {dev})", _ => "",
                    };
                    lookup = known?.Lookup;
                    if (name.Length == 0) continue;
                    ver = "";
                }
                if (name.Length == 0) continue;
                string maker = (Str(o, "AdapterCompatibility") ?? "") + " " + name;
                var g = new GpuDriverStatus { GpuName = name, NoDriver = basic, LookupName = lookup ?? name };
                if (maker.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
                {
                    g.Vendor = "NVIDIA"; g.Installed = NvidiaFriendly(ver);
                    g.OfficialPage = "https://www.nvidia.com/Download/index.aspx";
                }
                else if (maker.Contains("AMD", StringComparison.OrdinalIgnoreCase) || maker.Contains("Radeon", StringComparison.OrdinalIgnoreCase) || maker.Contains("Advanced Micro", StringComparison.OrdinalIgnoreCase))
                {
                    g.Vendor = "AMD";
                    g.Installed = basic ? ver : (ReadAmdAdrenalinVersion() ?? ver);
                    g.OfficialPage = "https://www.amd.com/en/support/download/drivers.html";
                }
                else if (maker.Contains("Intel", StringComparison.OrdinalIgnoreCase))
                {
                    g.Vendor = "Intel"; g.Installed = ver;
                    g.OfficialPage = "https://www.intel.com/content/www/us/en/download-center/home.html";
                }
                else { g.Vendor = ""; g.Installed = ver; }
                list.Add(g);
            }
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("drivermanager", swallowed); }
        return list;
    }

    /// <summary>Consulta a versão mais recente na NVIDIA (mesmo serviço da página oficial de drivers).</summary>
    public static async Task CheckNvidiaAsync(GpuDriverStatus g, bool studio, CancellationToken ct)
    {
        g.Latest = ""; g.DownloadUrl = ""; g.SizeText = "";
        try
        {
            var (psid, pfid) = await ResolveNvidiaIdsAsync(g.LookupName.Length > 0 ? g.LookupName : g.GpuName, ct);
            int osId = Environment.OSVersion.Version.Build >= 22000 ? 135 : 57; // 135 = Windows 11, 57 = Windows 10
            string url = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php" +
                         $"?func=DriverManualLookup&psid={psid}&pfid={pfid}&osID={osId}&languageCode=1033&beta=0&isWHQL=1&dch=1" +
                         $"&upCRD={(studio ? 1 : 0)}&qnf=0&sort1=1&numberOfResults=1";
            string json = await Http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(json);
            string? ver = null, dl = null, size = null;
            Find(doc.RootElement, ref ver, ref dl, ref size);
            if (string.IsNullOrEmpty(ver) || string.IsNullOrEmpty(dl))
            {
                g.Message = "A NVIDIA não devolveu um driver para esta placa. Use a página oficial.";
                return;
            }
            g.Latest = ver!.Trim();
            g.DownloadUrl = dl!.Replace("http://", "https://");
            g.SizeText = size ?? "";
            g.Message = g.UpdateAvailable ? $"Há um driver mais novo: {g.Latest} (instalado: {g.Installed})." : $"Você já está com o mais recente ({g.Installed}).";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { g.Message = "Não foi possível consultar a NVIDIA: " + ex.Message; }
    }


    /// <summary>
    /// AMD não tem API de versão: abre a página oficial do modelo (a URL segue um padrão) e procura o link direto do instalador.
    /// Se o site mudar ou bloquear, cai para abrir a página manualmente.
    /// </summary>
    public static async Task CheckAmdAsync(GpuDriverStatus g, CancellationToken ct)
    {
        g.Latest = ""; g.DownloadUrl = ""; g.SizeText = "";
        try
        {
            string lookup = g.LookupName.Length > 0 ? g.LookupName : g.GpuName;
            var m = Regex.Match(lookup, @"RX\s*(\d{3,4})\s*(XTX|XT|GRE|M|S)?", RegexOptions.IgnoreCase);
            string? page = null;
            if (m.Success)
            {
                int n = int.Parse(m.Groups[1].Value);
                string fam = n >= 1000 ? $"radeon-rx-{n / 1000}000-series" : $"radeon-rx-{n / 100 * 100}-series";
                string suffix = m.Groups[2].Success ? "-" + m.Groups[2].Value.ToLowerInvariant() : "";
                string rxSub = suffix == "-m" || suffix == "-s" ? "radeon-rx-laptop" : "radeon-rx";
                page = $"https://www.amd.com/en/support/downloads/drivers.html/graphics/{rxSub}/{fam}/amd-radeon-rx-{n}{suffix}.html";
            }
            else if (Regex.IsMatch(lookup, @"Radeon\s*(890M|880M|780M|760M|680M|660M)", RegexOptions.IgnoreCase))
            {
                g.OfficialPage = "https://www.amd.com/en/support/download/drivers.html";
                g.Message = $"AMD: gráfico integrado detectado ({lookup}). Use a detecção automática/Adrenalin oficial da AMD (instalado: {g.Installed}).";
                return;
            }
            else if (lookup.Contains("Vega", StringComparison.OrdinalIgnoreCase))
            {
                var vm = Regex.Match(lookup, @"Vega\s*(56|64)", RegexOptions.IgnoreCase);
                if (vm.Success) page = $"https://www.amd.com/en/support/downloads/drivers.html/graphics/radeon-rx/radeon-rx-vega-series/amd-radeon-rx-vega-{vm.Groups[1].Value}.html";
            }
            if (page == null) { g.Message = "AMD: modelo não reconhecido para consulta automática. Use a página oficial."; return; }
            g.OfficialPage = page;
            using var req = new HttpRequestMessage(HttpMethod.Get, page);
            req.Headers.Referrer = new Uri("https://www.amd.com/");
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                g.Message = $"AMD: o site respondeu HTTP {(int)resp.StatusCode}. Abra a página oficial do seu modelo.";
                return;
            }
            string html = await resp.Content.ReadAsStringAsync(ct);
            string osTag = Environment.OSVersion.Version.Build >= 22000 ? "win11" : "win10";
            var hit = Regex.Match(html, $@"https://drivers\.amd\.com/drivers/[^""'\s<>\\]*{osTag}[^""'\s<>\\]*\.exe", RegexOptions.IgnoreCase);
            if (!hit.Success) hit = Regex.Match(html, @"https://drivers\.amd\.com/drivers/[^""'\s<>\\]*win1[01][^""'\s<>\\]*\.exe", RegexOptions.IgnoreCase);
            if (!hit.Success) hit = Regex.Match(html, @"https://drivers\.amd\.com/drivers/[^""'\s<>\\]*\.exe", RegexOptions.IgnoreCase);
            if (!hit.Success) { g.Message = "AMD: o site não devolveu o link do instalador (pode estar protegido). Abra a página oficial do seu modelo."; return; }
            g.DownloadUrl = hit.Value;
            var v = Regex.Match(hit.Value, @"edition-([\d.]+)", RegexOptions.IgnoreCase);
            g.Latest = v.Success ? v.Groups[1].Value : Path.GetFileNameWithoutExtension(hit.Value);
            g.Message = $"AMD Software Adrenalin {g.Latest} disponível para o seu modelo. Compare com a versão mostrada no AMD Software (o Windows mostra {g.Installed}).";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { g.Message = "Não foi possível consultar a AMD: " + ex.Message; }
    }

    /// <summary>Intel Graphics/Arc: informa status e direciona para a página oficial de drivers WHQL da Intel.</summary>
    public static Task CheckIntelAsync(GpuDriverStatus g, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        g.Latest = ""; g.DownloadUrl = ""; g.SizeText = "";
        bool isArc = g.GpuName.Contains("Arc", StringComparison.OrdinalIgnoreCase);
        g.OfficialPage = isArc
            ? "https://www.intel.com/content/www/us/en/download/785597/intel-arc-iris-xe-graphics-windows.html"
            : "https://www.intel.com/content/www/us/en/download-center/home.html";
        g.Message = isArc
            ? $"Intel Arc detectada (driver instalado: {g.Installed}). Baixe o pacote oficial mais recente pelo link do fabricante."
            : $"Intel Graphics detectado (driver instalado: {g.Installed}). Use a página oficial da Intel ou do fabricante do notebook.";
        return Task.CompletedTask;
    }

    private static void Find(JsonElement e, ref string? ver, ref string? dl, ref string? size)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String)
                {
                    if (p.NameEquals("Version") && ver == null) ver = p.Value.GetString();
                    else if (p.NameEquals("DownloadURL") && dl == null) dl = p.Value.GetString();
                    else if (p.NameEquals("DownloadURLFileSize") && size == null) size = p.Value.GetString();
                }
                else Find(p.Value, ref ver, ref dl, ref size);
            }
        }
        else if (e.ValueKind == JsonValueKind.Array)
            foreach (var i in e.EnumerateArray()) Find(i, ref ver, ref dl, ref size);
    }

    /// <summary>Descobre os códigos de série (psid) e produto (pfid) da placa na base de drivers da NVIDIA.</summary>
    private static async Task<(int psid, int pfid)> ResolveNvidiaIdsAsync(string gpuName, CancellationToken ct)
    {
        bool mobile = Regex.IsMatch(gpuName, @"Laptop|Max-Q|Mobile|Notebook", RegexOptions.IgnoreCase);
        var m = Regex.Match(gpuName, @"(RTX\s*PRO|RTX|GTX|GT|Quadro)\s*(?:RTX\s*)?(A?\d{3,4})", RegexOptions.IgnoreCase);
        if (!m.Success) throw new InvalidOperationException("Modelo de placa não reconhecido: " + gpuName);
        string prefix = m.Groups[1].Value.ToUpperInvariant();
        string modelToken = m.Groups[2].Value.ToUpperInvariant();
        int.TryParse(modelToken.TrimStart('A'), out int n);

        string series;
        if (prefix.Contains("QUADRO") || prefix.Contains("PRO") || modelToken.StartsWith('A'))
            series = gpuName.Contains("RTX", StringComparison.OrdinalIgnoreCase) ? "NVIDIA RTX / Quadro" : "Quadro";
        else if (prefix == "RTX") series = $"RTX {n / 100} Series";
        else if (n >= 1600 && n < 1700) series = "16 Series";
        else if (n >= 1000 && n < 1100) series = "10 Series";
        else if (n >= 900 && n < 1000) series = "900 Series";
        else if (n >= 700 && n < 800) series = "700 Series";
        else series = $"{n / 100 * 100} Series";

        string xml = await Http.GetStringAsync("https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=2&ParentID=1", ct);
        var seriesList = XDocument.Parse(xml).Descendants("LookupValue")
            .Select(x => (Name: (string?)x.Element("Name") ?? "", Value: (string?)x.Element("Value") ?? "")).ToList();
        var cand = seriesList.Where(s => s.Name.Contains(series, StringComparison.OrdinalIgnoreCase)
                                         && s.Name.Contains("Notebook", StringComparison.OrdinalIgnoreCase) == mobile).OrderBy(s => s.Name.Length).ToList();
        if (cand.Count == 0) throw new InvalidOperationException("Série da placa não encontrada na NVIDIA (" + series + ").");
        int psid = int.Parse(cand[0].Value);

        xml = await Http.GetStringAsync($"https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3&ParentID={psid}", ct);
        var prods = XDocument.Parse(xml).Descendants("LookupValue")
            .Select(x => (Name: (string?)x.Element("Name") ?? "", Value: (string?)x.Element("Value") ?? "")).ToList();
        if (prods.Count == 0) throw new InvalidOperationException("Nenhum produto listado para a série.");
        string key = Regex.Replace(gpuName, @"^NVIDIA\s+", "", RegexOptions.IgnoreCase).Replace("Laptop GPU", "").Trim();
        var exact = prods.FirstOrDefault(p => string.Equals(p.Name.Trim(), key, StringComparison.OrdinalIgnoreCase));
        var pick = exact.Value != null ? exact : prods.FirstOrDefault(p => p.Name.Contains(m.Value, StringComparison.OrdinalIgnoreCase));
        if (pick.Value == null) pick = prods[0]; // o driver é unificado por série: qualquer produto da série devolve o mesmo
        return (psid, int.Parse(pick.Value));
    }

    /// <summary>Baixa o instalador oficial e confere a assinatura digital do fabricante. Devolve o caminho do arquivo.</summary>
    public static Task<string> DownloadAsync(GpuDriverStatus g, Action<string, double> progress, CancellationToken ct) =>
        DownloadSignedAsync(g.DownloadUrl,
            g.Vendor == "AMD" ? "Advanced Micro Devices" : g.Vendor == "Intel" ? "Intel Corporation" : "NVIDIA",
            "o driver", progress, ct);

    /// <summary>Baixa um instalador (com Referer da AMD quando é da AMD) e só o mantém se a assinatura for do fabricante esperado.</summary>
    public static async Task<string> DownloadSignedAsync(string url, string publisher, string what, Action<string, double> progress, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Endereço de download recusado (só HTTPS).");
        string name = Path.GetFileName(uri.AbsolutePath);
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) name = "driver.exe";
        Directory.CreateDirectory(DownloadFolder);
        string file = Path.Combine(DownloadFolder, name);
        progress($"Baixando {what}…", 0);
        await DownloadToFileAsync(url, file, what, progress, ct);

        progress("Conferindo a assinatura digital…", 1);
        VerifyPublisher(file, publisher);
        return file;
    }

    /// <summary>Baixa para este arquivo, com o Referer que o site da AMD exige. Não confere nada: quem chama valida antes de executar.</summary>
    internal static async Task DownloadToFileAsync(string url, string file, string what, Action<string, double> progress, CancellationToken ct)
    {
        const long maxDownloadBytes = 2L * 1024 * 1024 * 1024;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var reqUri) || reqUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Endereço de download recusado (só HTTPS).");
        using var dreq = new HttpRequestMessage(HttpMethod.Get, reqUri);
        if (reqUri.Host.EndsWith("amd.com", StringComparison.OrdinalIgnoreCase)) dreq.Headers.Referrer = new Uri("https://www.amd.com/");
        using var resp = await Http.SendAsync(dreq, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        if (resp.RequestMessage?.RequestUri is { } finalUri && finalUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Redirecionamento para endereço não HTTPS recusado.");
        long total = resp.Content.Headers.ContentLength ?? 0;
        if (total > maxDownloadBytes)
            throw new InvalidDataException("Arquivo do driver excede o limite de segurança (2 GB).");
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(file);
        var buf = new byte[1 << 20]; long done = 0; int r;
        var sw = Stopwatch.StartNew();
        while ((r = await src.ReadAsync(buf, ct)) > 0)
        {
            done += r;
            if (done > maxDownloadBytes)
                throw new InvalidDataException("Download do driver excedeu o limite de segurança (2 GB).");
            await dst.WriteAsync(buf.AsMemory(0, r), ct);
            double mb = done / 1048576.0, speed = mb / Math.Max(0.1, sw.Elapsed.TotalSeconds);
            progress($"Baixando {what}… {mb:F0} de {(total > 0 ? (total / 1048576.0).ToString("F0") : "?")} MB · {speed:F1} MB/s",
                     total > 0 ? (double)done / total : 0);
        }
    }

    /// <summary>Página oficial da AMD com o link direto (o site exige o Referer da própria AMD).</summary>
    public static async Task<string> GetAmdPageAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Referrer = new Uri("https://www.amd.com/");
        using var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    /// <summary>Confere somente leitura (não apaga o arquivo em caso de falha): uso em DLLs de driver no System32.</summary>
    internal static bool HasPublisher(string path, string publisher)
    {
        try
        {
            var info = Infrastructure.BinaryTrust.Inspect(path);
            if (info.State != Infrastructure.SignatureState.Valid || string.IsNullOrEmpty(info.Subject)) return false;
            return PublisherMatches(info.Subject, publisher, publisher + ", Inc.", publisher + " Corporation", publisher + " Inc.");
        }
        catch { return false; }
    }

    /// <summary>Exige assinatura válida do fabricante (O= ou CN= exatos). Se falhar por adulteração/outro emissor, apaga e lança.</summary>
    internal static void VerifyPublisher(string path, string publisher)
    {
        var info = Infrastructure.BinaryTrust.Inspect(path);
        if (info.State == Infrastructure.SignatureState.Unverifiable)
            throw new Infrastructure.UnverifiableSignatureException($"Não foi possível verificar a assinatura digital (0x{info.Code:X8}).");
        if (info.State != Infrastructure.SignatureState.Valid)
        {
            try { File.Delete(path); } catch (IOException) { }
            throw new InvalidOperationException($"Assinatura digital inválida (0x{info.Code:X8}). O arquivo foi descartado.");
        }
        string signer = info.Subject ?? "";
        if (!PublisherMatches(signer, publisher, publisher + ", Inc.", publisher + " Corporation", publisher + " Inc."))
        {
            try { File.Delete(path); } catch (IOException) { }
            throw new InvalidOperationException($"O arquivo está assinado por outro fabricante ({signer}). Foi descartado.");
        }
    }

    /// <summary>
    /// Faz parsing formal de Distinguished Name (X.500) e compara O= e CN= inteiros contra os nomes aceitos.
    /// </summary>
    internal static bool PublisherMatches(string subject, params string[] names)
    {
        if (string.IsNullOrWhiteSpace(subject) || names.Length == 0) return false;
        string parsed = subject;
        try { parsed = new X500DistinguishedName(subject).Decode(X500DistinguishedNameFlags.UseCommas); }
        catch (System.Security.Cryptography.CryptographicException) { }

        foreach (string rdn in SplitDnFields(parsed))
        {
            int eq = rdn.IndexOf('=');
            if (eq <= 0) continue;
            string tag = rdn[..eq].Trim();
            if (!tag.Equals("O", StringComparison.OrdinalIgnoreCase) && !tag.Equals("CN", StringComparison.OrdinalIgnoreCase)) continue;
            string val = UnquoteDnValue(rdn[(eq + 1)..]);
            if (names.Any(n => val.Equals(n, StringComparison.OrdinalIgnoreCase))) return true;
        }
        return false;
    }

    private static IEnumerable<string> SplitDnFields(string dn)
    {
        bool inQuotes = false;
        int start = 0;
        for (int i = 0; i < dn.Length; i++)
        {
            char c = dn[i];
            if (c == '\\' && i + 1 < dn.Length) { i++; continue; }
            if (c == '"') inQuotes = !inQuotes;
            else if (c == ',' && !inQuotes)
            {
                yield return dn[start..i];
                start = i + 1;
            }
        }
        if (start < dn.Length) yield return dn[start..];
    }

    private static string UnquoteDnValue(string raw)
    {
        string t = raw.Trim();
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"')
            t = t[1..^1].Replace("\"\"", "\"");
        return t.Replace(@"\,", ",").Trim();
    }

    private static async Task<string> TryRestorePointAsync()
    {
        try
        {
            var psi = new ProcessStartInfo(Infrastructure.ProcessRunner.SystemTool("powershell.exe"),
                "-NoProfile -NonInteractive -Command \"Checkpoint-Computer -Description 'tHg Optimization - antes do driver' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop\"")
            { UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await p.WaitForExitAsync(cts.Token);
            return p.ExitCode == 0 ? "Ponto de restauração criado." : "Ponto de restauração não criado (proteção do sistema desligada ou já criado hoje).";
        }
        catch { return "Ponto de restauração não criado."; }
    }

    // ------------------------------------------------------------------ Placa-mãe

    public static BoardInfo ReadBoard()
    {
        var b = new BoardInfo();
        try
        {
            var reg = Infrastructure.NativeSystemInfo.ReadMotherboardAndBios();
            if (reg is { } info)
            {
                b.Maker = info.BoardMaker;
                b.Model = info.BoardModel;
                if (info.BiosVersion.Length > 0)
                    b.Bios = info.BiosDate.Length > 0 ? $"{info.BiosVersion} ({info.BiosDate})" : info.BiosVersion;
            }
            if (b.Maker.Length == 0 && b.Model.Length == 0)
            {
                using var s = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
                using var col = s.Get();
                foreach (ManagementObject o in col) using (o) { b.Maker = Str(o, "Manufacturer") ?? ""; b.Model = Str(o, "Product") ?? ""; break; }
            }
            if (b.Bios.Length == 0)
            {
                using var s = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
                using var col = s.Get();
                foreach (ManagementObject o in col) using (o) { b.Bios = $"{Str(o, "SMBIOSBIOSVersion")} ({WmiDate(Str(o, "ReleaseDate"))})"; break; }
            }
            string sys = Infrastructure.NativeSystemInfo.ReadSystemManufacturer() ?? "";
            string sysModel = Infrastructure.NativeSystemInfo.ReadSystemModel() ?? "";
            if (sys.Length == 0 && sysModel.Length == 0)
            {
                using var s = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem");
                using var col = s.Get();
                foreach (ManagementObject o in col) using (o) { sys = Str(o, "Manufacturer") ?? ""; sysModel = Str(o, "Model") ?? ""; break; }
            }

            string all = b.Maker + " " + sys;
            string q = Uri.EscapeDataString(b.Model.Length > 0 && !b.Model.Contains("Default", StringComparison.OrdinalIgnoreCase) ? b.Model : sysModel);
            if (all.Contains("ASUS", StringComparison.OrdinalIgnoreCase))
            { b.Brand = "ASUS"; b.SupportUrl = "https://www.asus.com/support/download-center/"; }
            else if (all.Contains("Micro-Star", StringComparison.OrdinalIgnoreCase) || all.Contains("MSI", StringComparison.OrdinalIgnoreCase))
            { b.Brand = "MSI"; b.SupportUrl = "https://www.msi.com/search/" + q; }
            else if (all.Contains("GIGABYTE", StringComparison.OrdinalIgnoreCase))
            { b.Brand = "Gigabyte"; b.SupportUrl = "https://www.gigabyte.com/Support"; }
            else if (all.Contains("ASRock", StringComparison.OrdinalIgnoreCase))
            { b.Brand = "ASRock"; b.SupportUrl = "https://www.asrock.com/support/index.asp"; }
            else if (all.Contains("Dell", StringComparison.OrdinalIgnoreCase)) { b.Brand = "Dell"; b.SupportUrl = "https://www.dell.com/support/home/"; }
            else if (all.Contains("LENOVO", StringComparison.OrdinalIgnoreCase)) { b.Brand = "Lenovo"; b.SupportUrl = "https://support.lenovo.com/"; }
            else if (all.Contains("HP", StringComparison.OrdinalIgnoreCase) || all.Contains("Hewlett", StringComparison.OrdinalIgnoreCase)) { b.Brand = "HP"; b.SupportUrl = "https://support.hp.com/"; }
            else if (all.Contains("Acer", StringComparison.OrdinalIgnoreCase)) { b.Brand = "Acer"; b.SupportUrl = "https://www.acer.com/support"; }
            if (b.Maker.Length == 0) b.Maker = sys;
            if (b.Model.Length == 0) b.Model = sysModel;
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("drivermanager", swallowed); }
        return b;
    }

    // ------------------------------------------------------------------ Windows Update

    private static dynamic NewCom(string progId)
        => Activator.CreateInstance(Type.GetTypeFromProgID(progId) ?? throw new InvalidOperationException("Serviço do Windows Update indisponível."))!;

    public static Task<List<WuDriver>> SearchWindowsUpdateAsync() => Task.Run(() =>
    {
        var list = new List<WuDriver>();
        dynamic? session = null, searcher = null, result = null;
        try
        {
            session = NewCom("Microsoft.Update.Session");
            searcher = session.CreateUpdateSearcher();
            result = searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0");
            foreach (dynamic u in result.Updates)
                list.Add(new WuDriver { Title = (string)u.Title, SizeBytes = (long)Convert.ToInt64(u.MaxDownloadSize), Update = u });
            return list;
        }
        finally
        {
            ReleaseCom(result);
            ReleaseCom(searcher);
            ReleaseCom(session);
        }
    });

    public static Task<string> InstallWindowsUpdateAsync(List<WuDriver> items, Action<string> progress) => Task.Run(() =>
    {
        dynamic? session = null, coll = null, dl = null, inst = null, res = null;
        try
        {
            session = NewCom("Microsoft.Update.Session");
            coll = NewCom("Microsoft.Update.UpdateColl");
            foreach (var d in items) { dynamic u = d.Update!; try { u.AcceptEula(); } catch { } coll.Add(u); }
            progress("Baixando drivers do Windows Update…");
            dl = session.CreateUpdateDownloader();
            dl.Updates = coll;
            dl.Download();
            progress("Instalando…");
            inst = session.CreateUpdateInstaller();
            inst.Updates = coll;
            res = inst.Install();
            int code = (int)res.ResultCode; // 2 = sucesso, 3 = sucesso com erros
            bool reboot = (bool)res.RebootRequired;
            string r = code is 2 or 3 ? "Instalação concluída." : $"Instalação terminou com código {code}.";
            return r + (reboot ? " Reinicie o PC para finalizar." : "");
        }
        finally
        {
            foreach (var d in items) ReleaseCom(d.Update);
            ReleaseCom(res);
            ReleaseCom(inst);
            ReleaseCom(dl);
            ReleaseCom(coll);
            ReleaseCom(session);
        }
    });

    private static void ReleaseCom(object? obj)
    {
        try
        {
            if (obj != null && System.Runtime.InteropServices.Marshal.IsComObject(obj))
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(obj);
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("drivermanager", swallowed); }
    }

    // ------------------------------------------------------------------ Backup

    /// <summary>Exporta todos os drivers de terceiros para uma pasta (pnputil). Serve para reinstalar depois de formatar.</summary>
    public static async Task<string> BackupAsync(Action<string> progress, CancellationToken ct)
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                                  "tHgOptimization-Drivers", DateTime.Now.ToString("yyyyMMdd-HHmm"));
        Directory.CreateDirectory(dir);
        if (DduCleaner.PassesThroughReparse(dir))
            return "Backup cancelado: a pasta de destino atravessa um atalho/reparse point.";
        var psi = new ProcessStartInfo(Infrastructure.ProcessRunner.SystemTool("pnputil.exe"), $"/export-driver * \"{dir}\"")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        int n = 0;
        string? line;
        while ((line = await p.StandardOutput.ReadLineAsync(ct)) != null)
            if (line.Contains(".inf", StringComparison.OrdinalIgnoreCase)) progress($"Exportando drivers… {++n}");
        await p.WaitForExitAsync(ct);
        int folders = Directory.GetDirectories(dir).Length;
        return folders > 0 ? $"{folders} drivers salvos em {dir}" : "Nada foi exportado (execute o programa como administrador).";
    }
}
