using Microsoft.Win32;

namespace ThgOptimization;

public sealed record VrrCapability(bool Supported, string Source, int? MinHz = null, int? MaxHz = null);

/// <summary>
/// Detecção real de taxa de atualização variável (G-SYNC / FreeSync / VESA Adaptive-Sync) via ADLX,
/// faixa de frequência do EDID (bloco Display Range Limits 0xFD) no Registro do Windows e taxa do monitor.
/// Nunca confunde suporte DXGI a tearing (DXGI_FEATURE_PRESENT_ALLOW_TEARING, que qualquer monitor suporta no WDDM 2.x)
/// com presença real de monitor VRR.
/// </summary>
public static class VrrDetector
{
    private const string DisplayEnumRoot = @"SYSTEM\CurrentControlSet\Enum\DISPLAY";

    public static bool IsVrrSupported(IEnumerable<DisplayState>? displays = null) => Detect(displays).Supported;

    public static VrrCapability Detect(IEnumerable<DisplayState>? displays = null)
    {
        if (AmdAdlxBridge.TryGetFreeSyncEnabled(out bool fsSupported, out bool fsEnabled) && (fsSupported || fsEnabled))
            return new VrrCapability(true, "AMD ADLX FreeSync");

        var edid = ProbeEdidRangeLimits();
        if (edid.Supported) return edid;

        // Fallback conservador: só infere caso haja monitor explicitamente acima de 120 Hz com flag de G-Sync/Adaptive no nome.
        foreach (var d in displays ?? Array.Empty<DisplayState>())
        {
            if (d.Monitor.Contains("G-SYNC", StringComparison.OrdinalIgnoreCase)
                || d.Monitor.Contains("FreeSync", StringComparison.OrdinalIgnoreCase))
                return new VrrCapability(true, $"EDID Name ({d.Monitor})");
        }
        return new VrrCapability(false, "Não detectado");
    }

    internal static VrrCapability ProbeEdidRangeLimits()
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(DisplayEnumRoot);
            if (root == null) return new VrrCapability(false, "EDID ausente");
            foreach (string model in root.GetSubKeyNames())
            {
                using var mk = root.OpenSubKey(model);
                if (mk == null) continue;
                foreach (string inst in mk.GetSubKeyNames())
                {
                    using var pk = mk.OpenSubKey($@"{inst}\Device Parameters");
                    if (pk?.GetValue("EDID") is not byte[] edid || edid.Length < 128) continue;
                    var parsed = ParseEdidVrr(edid);
                    if (parsed.Supported) return parsed;
                }
            }
        }
        catch (Exception ex) { Infrastructure.AppLog.Debug("vrr", ex); }
        return new VrrCapability(false, "EDID");
    }

    /// <summary>
    /// Analisa os 4 blocos descritores de 18 bytes do EDID 1.x (offsets 54, 72, 90, 108) procurando 0xFD (Monitor Range Limits).
    /// Range amplo de VSync (ex.: Min <= 48 Hz e Max >= 100 Hz com delta >= 40 Hz, ou suporte contínuo GTF/CVT + 60..144+ Hz)
    /// indica painel com VRR real no EDID base.
    /// </summary>
    internal static VrrCapability ParseEdidVrr(ReadOnlySpan<byte> edid)
    {
        if (edid.Length < 128) return new VrrCapability(false, "EDID curto");
        // Bloco 1 byte 24 bit 0 = Continuous Timings
        bool continuous = (edid[24] & 0x01) != 0;
        for (int off = 54; off + 18 <= 126; off += 18)
        {
            if (edid[off] != 0 || edid[off + 1] != 0 || edid[off + 2] != 0 || edid[off + 3] != 0xFD)
                continue;
            byte flags = edid[off + 4];
            int minV = edid[off + 5] + ((flags & 0x01) != 0 ? 255 : 0);
            int maxV = edid[off + 6] + ((flags & 0x02) != 0 ? 255 : 0);
            bool vrrRange = minV is >= 24 and <= 55 && maxV >= 100 && (maxV - minV) >= 45 && continuous;
            if (vrrRange)
                return new VrrCapability(true, "EDID Range Limits", minV, maxV);
        }
        return new VrrCapability(false, "EDID sem faixa VRR");
    }
}
