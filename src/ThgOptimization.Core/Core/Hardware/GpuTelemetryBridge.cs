using LibreHardwareMonitor.Hardware;

namespace ThgOptimization.Core.Hardware;

public sealed record GpuTelemetrySnapshot(
    string HardwareName,
    float? CoreTemp,
    float? HotspotTemp,
    float? VramTemp,
    float? LoadPercent,
    uint? CoreClockMhz,
    uint? MemClockMhz,
    float? PowerWatts,
    float? PowerLimitWatts,
    float? CoreVoltageV,
    float? FanRpm,
    float? FanPercent,
    double? VramUsedGb,
    double? VramTotalGb,
    string PerfCapText,
    int? PState,
    uint? MemoryUtilPercent,
    uint? EncoderPercent,
    uint? DecoderPercent,
    string? PcieLink)
{
    public static readonly GpuTelemetrySnapshot Empty = new(
        "", null, null, null, null, null, null, null, null, null, null, null, null, null, "", null, null, null, null, null);
}

/// <summary>
/// Coleta unificada de telemetria de GPU (NVIDIA via NVML + LHM; AMD e Intel via LHM/D3D) numa única passagem,
/// evitando múltiplas chamadas síncronas na thread da UI e falhas de igualdade exata de nome (Radeon(TM), Intel(R) Arc(TM)).
/// </summary>
public static class GpuTelemetryBridge
{
    public static string NormalizeGpuName(string? name) =>
        string.IsNullOrEmpty(name)
            ? ""
            : name.Replace("(TM)", "", StringComparison.OrdinalIgnoreCase)
                  .Replace("(R)", "", StringComparison.OrdinalIgnoreCase)
                  .Replace(" ", "");

    public static bool MatchesGpu(string rowHardware, string? targetNorm)
    {
        if (string.IsNullOrEmpty(targetNorm)) return true;
        string hwNorm = NormalizeGpuName(rowHardware);
        return hwNorm.Equals(targetNorm, StringComparison.OrdinalIgnoreCase)
               || hwNorm.Contains(targetNorm, StringComparison.OrdinalIgnoreCase)
               || targetNorm.Contains(hwNorm, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsIntegratedHardware(IHardware hw)
    {
        if (hw.HardwareType is not (HardwareType.GpuAmd or HardwareType.GpuIntel or HardwareType.GpuNvidia))
            return false;
        string v = hw.HardwareType switch
        {
            HardwareType.GpuNvidia => "NVIDIA",
            HardwareType.GpuAmd => "AMD",
            HardwareType.GpuIntel => "Intel",
            _ => "",
        };
        return !GpuCapabilities.Detect(hw.Name, v, null, 0).IsDiscrete;
    }

    public static GpuTelemetrySnapshot Read(IReadOnlyList<SensorRow> rows, GpuInfo? primaryGpu, bool pollNvml = true)
    {
        string targetName = primaryGpu?.Name ?? "";
        string? targetNorm = targetName.Length > 0 ? NormalizeGpuName(targetName) : null;

        float? firstTemp = null, coreTemp = null, hotspotTemp = null, vramTemp = null;
        float? loadPct = null, coreClk = null, memClk = null;
        float? powerPkgTotal = null, powerFirst = null, voltage = null, fanRpm = null, fanPct = null;
        float? vramUsedMb = null, vramTotalMb = null;
        string matchedHw = targetName;

        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.HardwareType is not (HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)) continue;
            if (!MatchesGpu(r.Hardware, targetNorm)) continue;
            if (r.RawValue is not float val) continue;
            if (matchedHw.Length == 0) matchedHw = r.Hardware;

            switch (r.Type)
            {
                case SensorType.Temperature when val > 0:
                    firstTemp ??= val;
                    if (r.Name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase)) hotspotTemp ??= val;
                    else if (r.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase)) vramTemp ??= val;
                    else if (r.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase)) coreTemp ??= val;
                    break;
                case SensorType.Load:
                    if (r.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase)) loadPct = val;
                    else if (loadPct == null && r.Name.Equals("D3D 3D", StringComparison.OrdinalIgnoreCase)) loadPct = val;
                    break;
                case SensorType.Clock when val > 0:
                    if (r.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase)) coreClk ??= val;
                    else if (r.Name.Equals("GPU Memory", StringComparison.OrdinalIgnoreCase)) memClk ??= val;
                    break;
                case SensorType.Power when val >= 0:
                    powerFirst ??= val;
                    if (r.Name.Contains("Package", StringComparison.OrdinalIgnoreCase)
                        || r.Name.Contains("Total", StringComparison.OrdinalIgnoreCase)
                        || r.Name.Contains("Board", StringComparison.OrdinalIgnoreCase))
                        powerPkgTotal ??= val;
                    break;
                case SensorType.Voltage when val > 0:
                    if (r.Name.StartsWith("GPU Core", StringComparison.OrdinalIgnoreCase)) voltage ??= val;
                    break;
                case SensorType.Fan when val > 0:
                    if (r.Name.StartsWith("GPU Fan", StringComparison.OrdinalIgnoreCase)) fanRpm ??= val;
                    break;
                case SensorType.Control when val >= 0:
                    if (r.Name.StartsWith("GPU Fan", StringComparison.OrdinalIgnoreCase)) fanPct ??= val;
                    break;
                case SensorType.SmallData when val >= 0:
                    if (r.Name.Equals("GPU Memory Used", StringComparison.OrdinalIgnoreCase)) vramUsedMb ??= val;
                    else if (vramUsedMb == null && r.Name.Equals("D3D Dedicated Memory Used", StringComparison.OrdinalIgnoreCase)) vramUsedMb = val;
                    else if (r.Name.Equals("GPU Memory Total", StringComparison.OrdinalIgnoreCase)) vramTotalMb ??= val;
                    break;
            }
        }

        uint? finalCoreClk = coreClk is > 0 ? (uint)coreClk.Value : null;
        uint? finalMemClk = memClk is > 0 ? (uint)memClk.Value : null;
        float? finalPower = powerPkgTotal ?? powerFirst;
        float? powerLimit = null;
        double? vramUsedGb = vramUsedMb.HasValue && vramTotalMb is > 0 ? vramUsedMb.Value / 1024.0 : null;
        double? vramTotalGb = vramTotalMb is > 0 ? vramTotalMb.Value / 1024.0 : null;
        string perfCap = "";
        int? pstate = null;
        uint? memUtil = null, encUtil = null, decUtil = null;
        string? pcieLink = null;

        IntPtr h = pollNvml && primaryGpu != null ? primaryGpu.NvmlHandle : IntPtr.Zero;
        if (h != IntPtr.Zero)
        {
            if (Nvml.Clock(h, Nvml.ClockGraphics) is uint gc && gc > 0) finalCoreClk = gc;
            if (Nvml.Clock(h, Nvml.ClockMem) is uint mc && mc > 0) finalMemClk = mc;
            if (Nvml.PowerUsageMw(h) is uint pw) finalPower = pw / 1000f;
            if (Nvml.PowerLimitMw(h) is uint pl && pl > 0) powerLimit = pl / 1000f;
            if (Nvml.MemoryInfo(h) is Nvml.Memory nm && nm.Total > 0)
            {
                vramUsedGb = nm.Used / 1073741824.0;
                vramTotalGb = nm.Total / 1073741824.0;
            }
            if (Nvml.ThrottleReasons(h) is ulong reasons) perfCap = FormatNvmlPerfCap(reasons);
            pstate = Nvml.PState(h);
            if (Nvml.Util(h) is Nvml.Utilization u) memUtil = u.Memory;
            encUtil = Nvml.EncoderUtil(h);
            decUtil = Nvml.DecoderUtil(h);
            if (Nvml.CurPcieGen(h) is uint gen && Nvml.CurPcieWidth(h) is uint width)
                pcieLink = $"PCIe {gen}.0 x{width}";
        }
        else if (primaryGpu != null)
        {
            float? effTemp = coreTemp ?? firstTemp;
            if (hotspotTemp >= 105f || effTemp >= 92f) perfCap = "Térmico";
            else if (loadPct is < 10f && finalCoreClk is < 600) perfCap = "Ociosa";
            else if (loadPct >= 95f) perfCap = "Carga total";
            else if (loadPct.HasValue || effTemp.HasValue) perfCap = "Normal";
        }

        if (vramTotalGb == null && primaryGpu is { VramBytes: > 0 } g && vramUsedMb.HasValue)
        {
            vramTotalGb = g.VramBytes / 1073741824.0;
            vramUsedGb = vramUsedMb.Value / 1024.0;
        }

        return new GpuTelemetrySnapshot(
            matchedHw,
            coreTemp ?? firstTemp,
            hotspotTemp,
            vramTemp,
            loadPct,
            finalCoreClk,
            finalMemClk,
            finalPower,
            powerLimit,
            voltage,
            fanRpm,
            fanPct,
            vramUsedGb,
            vramTotalGb,
            perfCap,
            pstate,
            memUtil,
            encUtil,
            decUtil,
            pcieLink);
    }

    internal static string FormatNvmlPerfCap(ulong r)
    {
        var parts = new List<string>(2);
        if ((r & 0x4) != 0) parts.Add("Energia");
        if ((r & 0x60) != 0) parts.Add("Térmico");
        if ((r & 0x8) != 0) parts.Add("HW slowdown");
        if ((r & 0x80) != 0) parts.Add("Power brake");
        if (parts.Count == 0) return (r & 0x1) != 0 ? "Ociosa" : "Nenhum";
        return string.Join(" + ", parts);
    }
}
