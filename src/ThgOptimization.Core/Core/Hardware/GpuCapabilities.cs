using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace ThgOptimization.Core.Hardware;

public enum VramTier { Unknown, Low, Tight, Large }

public enum DriverLifecycle { Active, LegacyBranch, Eol }

/// <summary>
/// Capacidades reais da placa de vídeo (AMD, NVIDIA, Intel — placas antigas e recentes) usadas para
/// adaptar recomendações, perfis de driver, limites térmicos e evitar falsos alertas em placas legadas.
/// </summary>
public sealed record GpuCapabilities(
    string Vendor,
    string Arch,
    bool IsDiscrete,
    bool IsMobile,
    bool IsRtx,
    bool SupportsDxr,
    bool SupportsMeshShaders,
    bool SupportsRebar,
    bool SupportsHags,
    bool HasHotspot,
    double? VramGb,
    VramTier VramTier,
    DriverLifecycle DriverLifecycle,
    int CoresPerUnit,
    string UnitLabel,
    string RecommendedUpscaler)
{
    private static readonly ConcurrentDictionary<(string Name, string Vendor, string Arch, ulong Vram), GpuCapabilities> Cache = new();

    public static GpuCapabilities Detect(GpuInfo? gpu) =>
        gpu == null
            ? Detect("", "", null, 0)
            : Detect(gpu.Name, gpu.Vendor, ExtractArch(gpu), gpu.VramBytes);

    public static GpuCapabilities Detect(string name, string vendor, string? arch, ulong vramBytes)
    {
        string n = name ?? "";
        string a = arch ?? "";
        return Cache.GetOrAdd((n, vendor ?? "", a, vramBytes), static k => DetectCore(k.Name, k.Vendor, k.Arch, k.Vram));
    }

    private static GpuCapabilities DetectCore(string n, string vendor, string arch, ulong vramBytes)
    {
        string v = NormalizeVendor(vendor, n);
        bool mobile = RxMobile.IsMatch(n);
        bool igpu = IsIntegratedName(n, v);
        bool discrete = !igpu;
        string resolvedArch = !string.IsNullOrWhiteSpace(arch) && arch != "—" ? arch : InferArch(n, v);
        double? vramGb = vramBytes > 0 ? Math.Ceiling(vramBytes / (double)(1UL << 30) - 0.15) : null;
        var vramTier = vramGb switch
        {
            null => VramTier.Unknown,
            <= 4 => VramTier.Low,
            <= 8 => VramTier.Tight,
            _ => VramTier.Large,
        };

        bool isGtx = v == "NVIDIA" && n.Contains("GTX", StringComparison.OrdinalIgnoreCase);
        bool isRtx = v == "NVIDIA" && !isGtx && (n.Contains("RTX", StringComparison.OrdinalIgnoreCase) || resolvedArch is "Blackwell" or "Ada Lovelace" or "Ampere");

        bool supportsDxr = resolvedArch switch
        {
            "Blackwell" or "Ada Lovelace" or "Ampere" => true,
            "Turing" => isRtx, // GTX 16xx não tem RT cores dedicados
            "RDNA 4" or "RDNA 3.5" or "RDNA 3" or "RDNA 2" => true,
            "Xe2-HPG" or "Xe2-LPG" or "Xe-HPG" or "Xe-LPG" => true,
            _ => false,
        };

        bool supportsMesh = resolvedArch is "Blackwell" or "Ada Lovelace" or "Ampere" or "Turing"
            or "RDNA 4" or "RDNA 3.5" or "RDNA 3" or "RDNA 2" or "Xe-HPG" or "Xe2-HPG";

        bool supportsRebar = resolvedArch switch
        {
            "Kepler" or "Maxwell" or "Polaris" or "Vega" or "GCN 1/2/3" or "Fermi" or "Turing" or "Pascal" or "Intel UHD/Iris" => false,
            _ => true,
        };

        bool supportsHags = resolvedArch switch
        {
            "Kepler" or "Maxwell" or "Polaris" or "Vega" or "GCN 1/2/3" or "Fermi" => false,
            _ => true,
        };

        // NVIDIA Blackwell (RTX 50) removeu a leitura do sensor de Hot Spot; só Ada, Ampere e Turing (e AMD) mantêm.
        bool hasHotspot = v == "AMD" || (v == "NVIDIA" && resolvedArch is "Ada Lovelace" or "Ampere" or "Turing");

        var lifecycle = resolvedArch switch
        {
            "Kepler" or "Maxwell" or "GCN 1/2/3" or "Fermi" => DriverLifecycle.Eol,
            "Pascal" or "Polaris" or "Vega" => DriverLifecycle.LegacyBranch,
            _ => DriverLifecycle.Active,
        };

        int coresPerUnit = (v, resolvedArch) switch
        {
            ("NVIDIA", "Turing") => 64,
            ("NVIDIA", "Kepler") => 192,
            ("NVIDIA", _) => 128,
            ("Intel", "Xe2-HPG" or "Xe2-LPG" or "Xe-HPG" or "Xe-LPG") => 128,
            ("Intel", _) => 16,
            _ => 64,
        };

        string unitLabel = v switch
        {
            "NVIDIA" => "SMs",
            "Intel" => "Xe-Cores",
            _ => "Compute units",
        };

        string upscaler = (v, isRtx, resolvedArch) switch
        {
            ("NVIDIA", true, "Blackwell") => "DLSS 4 (Transformer / MFG)",
            ("NVIDIA", true, "Ada Lovelace") => "DLSS 3 (Frame Generation)",
            ("NVIDIA", true, _) => "DLSS 2 / FSR 3",
            ("NVIDIA", false, _) => "FSR 2/3 · XeSS (DP4a) · NIS",
            ("AMD", _, "RDNA 4") => "FSR 4 · Anti-Lag 2",
            ("AMD", _, _) => "FSR 2/3 · XeSS (DP4a)",
            ("Intel", _, "Xe2-HPG" or "Xe2-LPG") => "XeSS 2 · XeLL",
            ("Intel", _, _) => "XeSS · FSR 2/3",
            _ => "FSR 2/3",
        };

        return new GpuCapabilities(
            v, resolvedArch, discrete, mobile, isRtx,
            supportsDxr, supportsMesh, supportsRebar, supportsHags, hasHotspot,
            vramGb, vramTier, lifecycle, coresPerUnit, unitLabel, upscaler);
    }

    private static string? ExtractArch(GpuInfo gpu) =>
        gpu.Sections.FirstOrDefault(s => s.Header == "IDENTIFICAÇÃO")
           ?.Children.FirstOrDefault(n => n.Header == "Arquitetura")?.Value;

    private static string NormalizeVendor(string vendor, string name)
    {
        if (vendor is "NVIDIA" or "AMD" or "Intel") return vendor;
        if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || name.Contains("GeForce", StringComparison.OrdinalIgnoreCase)) return "NVIDIA";
        if (name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase)) return "AMD";
        if (name.Contains("Intel", StringComparison.OrdinalIgnoreCase) || name.Contains("Arc", StringComparison.OrdinalIgnoreCase)) return "Intel";
        return vendor;
    }

    private static readonly Regex RxMobile = new(@"\b(Laptop|Max-Q|Mobile|Notebook)\b|(\d{3,4}M\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxAmdIgpu = new(@"\bRadeon\s*(\(TM\)\s*)?Graphics\b|\bVega\s*\d{1,2}\b|\b(680M|780M|890M|880M|660M|760M)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxIntelArcIgpu = new(@"\bArc(?:\s*\(TM\))?\s*(140V|130V|Graphics)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Rx50 = new(@"RTX\s*50\d\d", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Rx40 = new(@"RTX\s*40\d\d", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Rx30 = new(@"RTX\s*30\d\d", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Rx20 = new(@"(RTX\s*20\d\d|GTX\s*16\d\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Rx10 = new(@"GTX\s*10\d\d|GT\s*10\d\d", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Rx900 = new(@"GTX\s*9\d\d|GTX\s*750", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Rx600 = new(@"GTX\s*(6\d\d|7\d\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxRdna4 = new(@"RX\s*90\d\d", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxRdna35 = new(@"\b(880M|890M)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxRdna3 = new(@"RX\s*7\d\d\d|780M|760M", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxRdna2 = new(@"RX\s*6\d\d\d|680M|660M", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxRdna1 = new(@"RX\s*5\d\d\d", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxVega = new(@"Vega", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxPolaris = new(@"RX\s*[45]\d\d", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxGcn = new(@"R[579]\s*\d{3}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxXe2Lpg = new(@"\b(140V|130V)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxXe2Hpg = new(@"Arc(?:\s*\(TM\))?\s*B\d{3}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxXeHpg = new(@"Arc(?:\s*\(TM\))?\s*A\d{3}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex RxXeLpg = new(@"Arc(?:\s*\(TM\))?\s*Graphics", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static bool IsIntegratedName(string name, string vendor)
    {
        if (vendor == "AMD")
            return RxAmdIgpu.IsMatch(name) && !name.Contains("RX ", StringComparison.OrdinalIgnoreCase);
        if (vendor == "Intel")
            return !name.Contains("Arc", StringComparison.OrdinalIgnoreCase) || RxIntelArcIgpu.IsMatch(name);
        return false;
    }

    internal static string InferArch(string name, string vendor)
    {
        if (vendor == "NVIDIA")
        {
            if (Rx50.IsMatch(name)) return "Blackwell";
            if (Rx40.IsMatch(name)) return "Ada Lovelace";
            if (Rx30.IsMatch(name)) return "Ampere";
            if (Rx20.IsMatch(name)) return "Turing";
            if (Rx10.IsMatch(name)) return "Pascal";
            if (Rx900.IsMatch(name)) return "Maxwell";
            if (Rx600.IsMatch(name)) return "Kepler";
        }
        else if (vendor == "AMD")
        {
            if (RxRdna4.IsMatch(name)) return "RDNA 4";
            if (RxRdna35.IsMatch(name)) return "RDNA 3.5";
            if (RxRdna3.IsMatch(name)) return "RDNA 3";
            if (RxRdna2.IsMatch(name)) return "RDNA 2";
            if (RxRdna1.IsMatch(name)) return "RDNA 1";
            if (RxVega.IsMatch(name)) return "Vega";
            if (RxPolaris.IsMatch(name)) return "Polaris";
            if (RxGcn.IsMatch(name)) return "GCN 1/2/3";
        }
        else if (vendor == "Intel")
        {
            if (RxXe2Lpg.IsMatch(name)) return "Xe2-LPG";
            if (RxXe2Hpg.IsMatch(name)) return "Xe2-HPG";
            if (RxXeHpg.IsMatch(name)) return "Xe-HPG";
            if (RxXeLpg.IsMatch(name)) return "Xe-LPG";
            return "Intel UHD/Iris";
        }
        return "Desconhecida";
    }
}
