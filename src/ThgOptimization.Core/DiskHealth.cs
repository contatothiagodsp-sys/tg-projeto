using System.Buffers.Binary;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32.SafeHandles;
using ThgOptimization.Infrastructure;

namespace ThgOptimization;

public enum DiskVerdict { Good, Warning, Critical, Unknown }

/// <summary>Cartão de saúde de um disco físico (já com os textos prontos para a tela e para o relatório).</summary>
public sealed class DiskHealthCard
{
    public int Index { get; init; }
    public string Title { get; init; } = "";
    public string Meta { get; init; } = "";
    public string Serial { get; init; } = "";
    public DiskVerdict Verdict { get; init; } = DiskVerdict.Unknown;
    /// <summary>Texto do selo; quando vazio, usa o padrão de saúde de disco. (Também usado por Energia e Rede.)</summary>
    public string? Label { get; init; }
    public string VerdictText => Label ?? Verdict switch
    {
        DiskVerdict.Good => "SAUDÁVEL",
        DiskVerdict.Warning => "ATENÇÃO",
        DiskVerdict.Critical => "CRÍTICO",
        _ => "SEM DADOS"
    };
    /// <summary>Atenção, crítico e "sem dados" ganham destaque (selo preenchido); saudável fica só com contorno.</summary>
    public bool IsAlert => Verdict != DiskVerdict.Good;
    public string Reasons { get; init; } = "";
    public List<KeyValuePair<string, string>> Metrics { get; init; } = new();
}

/// <summary>
/// Lê a saúde dos discos pelo próprio Windows (API de armazenamento + S.M.A.R.T. do WMI) e, quando faltar dado,
/// completa com os sensores do LibreHardwareMonitor. Nada é escrito no disco.
/// </summary>
public static class DiskHealth
{
    private const string StorageScope = @"\\.\root\Microsoft\Windows\Storage";

    private sealed class Raw
    {
        public int Index;
        public string Model = "", Serial = "", Firmware = "", Bus = "", Media = "";
        public long Size;
        public int Health = 5;           // 0 saudável, 1 atenção, 2 não saudável, 5 desconhecido
        public string Pnp = "";
        public bool? PredictFail;
        public double? Temp, TempMax, Wear;
        public long? PowerOnHours, ReadErr, WriteErr, ReadErrUncorrected, WriteErrUncorrected, StartStop;
        public double? WrittenGb, ReadGb;
        public string Letters = "";
    }

    public static List<DiskHealthCard> Read(IEnumerable<SensorRow>? sensors = null)
    {
        var raws = new Dictionary<int, Raw>();

        // 1) Base: Win32_DiskDrive (existe em qualquer Windows)
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Index, Model, SerialNumber, FirmwareRevision, InterfaceType, Size, PNPDeviceID, MediaType FROM Win32_DiskDrive");
            using var col = s.Get();
            foreach (ManagementObject d in col)
            using (d)
            {
                int idx = Convert.ToInt32(d["Index"] ?? 0);
                string pnp = d["PNPDeviceID"]?.ToString() ?? "";
                raws[idx] = new Raw
                {
                    Index = idx,
                    Model = d["Model"]?.ToString()?.Trim() ?? $"Disco {idx}",
                    Serial = d["SerialNumber"]?.ToString()?.Trim() ?? "",
                    Firmware = d["FirmwareRevision"]?.ToString()?.Trim() ?? "",
                    Bus = pnp.StartsWith("USBSTOR", StringComparison.OrdinalIgnoreCase) ? "USB" : (d["InterfaceType"]?.ToString() ?? ""),
                    Size = Convert.ToInt64(d["Size"] ?? 0L),
                    Pnp = pnp,
                };
            }
        }
        catch (Exception ex) { return new List<DiskHealthCard> { ErrorCard(ex.Message) }; }

        // 2) API de armazenamento: tipo de mídia, saúde geral e contadores de confiabilidade (temperatura, desgaste, horas...)
        try
        {
            var scope = new ManagementScope(StorageScope);
            scope.Connect();
            var idByDeviceId = new Dictionary<string, int>();
            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, HealthStatus, MediaType, BusType FROM MSFT_PhysicalDisk")))
            using (var col = s.Get())
                foreach (ManagementObject d in col)
                using (d)
                {
                    string devId = d["DeviceId"]?.ToString() ?? "";
                    if (!int.TryParse(devId, out int idx) || !raws.TryGetValue(idx, out var r)) continue;
                    idByDeviceId[devId] = idx;
                    r.Health = Convert.ToInt32(d["HealthStatus"] ?? 5);
                    r.Media = Convert.ToInt32(d["MediaType"] ?? 0) switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "" };
                    int bus = Convert.ToInt32(d["BusType"] ?? 0);
                    r.Bus = bus switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 10 => "SAS", 8 => "RAID", _ => r.Bus };
                }

            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, Temperature, TemperatureMax, Wear, PowerOnHours, ReadErrorsTotal, WriteErrorsTotal, ReadErrorsUncorrected, WriteErrorsUncorrected, StartStopCycleCount FROM MSFT_StorageReliabilityCounter")))
            using (var col = s.Get())
                foreach (ManagementObject c in col)
                using (c)
                {
                    string devId = c["DeviceId"]?.ToString() ?? "";
                    if (!idByDeviceId.TryGetValue(devId, out int idx)) continue;
                    var r = raws[idx];
                    r.Temp = Num(c["Temperature"]);
                    r.TempMax = Num(c["TemperatureMax"]);
                    r.Wear = Num(c["Wear"]);
                    r.PowerOnHours = (long?)Num(c["PowerOnHours"]);
                    r.ReadErr = (long?)Num(c["ReadErrorsTotal"]);
                    r.WriteErr = (long?)Num(c["WriteErrorsTotal"]);
                    r.ReadErrUncorrected = (long?)Num(c["ReadErrorsUncorrected"]);
                    r.WriteErrUncorrected = (long?)Num(c["WriteErrorsUncorrected"]);
                    r.StartStop = (long?)Num(c["StartStopCycleCount"]);
                }
        }
        catch { /* sem a API de armazenamento (ou sem permissão): segue só com o resto */ }

        // 3) S.M.A.R.T. "falha prevista" (o disco avisa que vai falhar)
        try
        {
            using var s = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus");
            using var col = s.Get();
            foreach (ManagementObject p in col)
            using (p)
            {
                string inst = p["InstanceName"]?.ToString() ?? "";
                bool fail = p["PredictFailure"] is bool b && b;
                foreach (var r in raws.Values)
                    if (r.Pnp.Length > 0 && inst.StartsWith(r.Pnp, StringComparison.OrdinalIgnoreCase))
                        r.PredictFail = (r.PredictFail ?? false) || fail;
            }
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("diskhealth", swallowed); }

        // 4) Letras das unidades de cada disco
        try { FillLetters(raws); } catch { }

        // 5) SMART NVMe direto via IOCTL_STORAGE_QUERY_PROPERTY (Log Page 0x02) + fallback via ThgAgent elevado + WMI/LHM
        Dictionary<int, NvmeSmartLog>? agentNvme = null;
        bool agentNvmeQueried = false;
        foreach (var r in raws.Values)
        {
            if (r.Bus != "NVMe") continue;
            var nvme = TryReadNvmeSmart(r.Index);
            if (nvme == null)
            {
                if (!agentNvmeQueried)
                {
                    agentNvmeQueried = true;
                    agentNvme = TryReadNvmeFromAgent();
                }
                if (agentNvme != null) agentNvme.TryGetValue(r.Index, out nvme);
            }
            if (nvme != null)
            {
                if (nvme.CompositeTempC is > 0) r.Temp ??= nvme.CompositeTempC;
                r.Wear ??= nvme.PercentageUsed;
                if (nvme.PowerOnHours >= 0) r.PowerOnHours ??= nvme.PowerOnHours;
                if (nvme.WrittenGb > 0) r.WrittenGb ??= nvme.WrittenGb;
                if (nvme.ReadGb > 0) r.ReadGb ??= nvme.ReadGb;
                if (nvme.MediaErrors > 0) r.ReadErrUncorrected = Math.Max(r.ReadErrUncorrected ?? 0, nvme.MediaErrors);
                if (nvme.CriticalWarning != 0) r.PredictFail = true;
            }
        }

        // 6) Completa com os sensores do LibreHardwareMonitor
        if (sensors != null)
        {
            var list = sensors.Where(x => x.HardwareType == HardwareType.Storage).ToList();
            foreach (var r in raws.Values)
            {
                var mine = list.Where(x => x.Hardware.Contains(r.Model, StringComparison.OrdinalIgnoreCase) ||
                                           r.Model.Contains(x.Hardware, StringComparison.OrdinalIgnoreCase)).ToList();
                if (mine.Count == 0) continue;
                if (r.Temp == null)
                    r.Temp = mine.FirstOrDefault(x => x.Type == SensorType.Temperature && x.RawValue is > 0)?.RawValue;
                if (r.Wear == null)
                {
                    var used = mine.FirstOrDefault(x => x.Name.Contains("Percentage Used", StringComparison.OrdinalIgnoreCase))?.RawValue;
                    var left = mine.FirstOrDefault(x => x.Name.Contains("Remaining Life", StringComparison.OrdinalIgnoreCase))?.RawValue;
                    if (used != null) r.Wear = used;
                    else if (left != null) r.Wear = 100 - left;
                }
                r.WrittenGb ??= mine.FirstOrDefault(x => x.Name.Contains("Data Written", StringComparison.OrdinalIgnoreCase) ||
                                                       x.Name.Contains("Host Writes", StringComparison.OrdinalIgnoreCase))?.RawValue;
                r.ReadGb ??= mine.FirstOrDefault(x => x.Name.Contains("Data Read", StringComparison.OrdinalIgnoreCase) ||
                                                    x.Name.Contains("Host Reads", StringComparison.OrdinalIgnoreCase))?.RawValue;
            }
        }

        return raws.Values.OrderBy(r => r.Index).Select(ToCard).ToList();
    }

    private static double? Num(object? v)
    {
        if (v == null) return null;
        try
        {
            double d = Convert.ToDouble(v);
            // 0xFFFF.. / valores gigantes = "não suportado" em vários drivers
            return d < 0 || d > 1e12 ? null : d;
        }
        catch { return null; }
    }

    private static DiskHealthCard ErrorCard(string msg) => new()
    {
        Title = "Não foi possível ler os discos",
        Verdict = DiskVerdict.Unknown,
        Reasons = msg,
    };

    private static void FillLetters(Dictionary<int, Raw> raws)
    {
        var diskOfPart = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var s = new ManagementObjectSearcher("SELECT Antecedent, Dependent FROM Win32_DiskDriveToDiskPartition"))
        using (var col = s.Get())
            foreach (ManagementObject a in col)
            using (a)
                if (RefId(a["Antecedent"]) is string disk && RefId(a["Dependent"]) is string part) diskOfPart[part] = disk;

        var letters = new Dictionary<int, List<string>>();
        using (var s = new ManagementObjectSearcher("SELECT Antecedent, Dependent FROM Win32_LogicalDiskToPartition"))
        using (var col = s.Get())
            foreach (ManagementObject a in col)
            using (a)
                if (RefId(a["Antecedent"]) is string part && RefId(a["Dependent"]) is string letter &&
                    diskOfPart.TryGetValue(part, out var disk))
                {
                    var m = Regex.Match(disk, @"PHYSICALDRIVE(\d+)", RegexOptions.IgnoreCase);
                    if (!m.Success) continue;
                    int idx = int.Parse(m.Groups[1].Value);
                    if (!letters.TryGetValue(idx, out var l)) letters[idx] = l = new List<string>();
                    l.Add(letter);
                }
        foreach (var kv in letters)
            if (raws.TryGetValue(kv.Key, out var r)) r.Letters = string.Join(" ", kv.Value.Distinct().OrderBy(x => x));
    }

    private static string? RefId(object? reference)
    {
        var m = Regex.Match(reference?.ToString() ?? "", "DeviceID=\"(.*)\"");
        return m.Success ? m.Groups[1].Value.Replace("\\\\", "\\") : null;
    }

    private static DiskHealthCard ToCard(Raw r)
    {
        bool isSsd = r.Media == "SSD" || r.Bus == "NVMe";
        bool isUsb = r.Bus == "USB";
        var crit = new List<string>();
        var warn = new List<string>();
        bool anyData = r.Health != 5 || r.PredictFail != null || r.Wear != null || r.Temp != null || r.PowerOnHours != null;

        if (r.PredictFail == true) crit.Add("O próprio disco avisa (S.M.A.R.T.) que deve falhar em breve. Faça backup agora.");
        if (r.Health == 2) crit.Add("O Windows classifica o disco como NÃO saudável.");
        else if (r.Health == 1) warn.Add("O Windows classifica a saúde do disco como \"atenção\".");

        if (r.Wear is double w)
        {
            if (w >= 95) crit.Add($"Desgaste de {w:0}%: o SSD está no fim da vida útil. Troque e faça backup.");
            else if (w >= 80) warn.Add($"Desgaste de {w:0}%: o SSD já gastou boa parte da vida útil. Planeje a troca.");
        }
        if (r.Temp is double t)
        {
            double okMax = isSsd ? 70 : 55, critMax = isSsd ? 85 : 65;
            if (t >= critMax) crit.Add($"Temperatura de {t:0} °C é muito alta para este disco.");
            else if (t >= okMax) warn.Add($"Temperatura de {t:0} °C está alta. Melhore a ventilação.");
        }
        if (r.ReadErrUncorrected > 0 || r.WriteErrUncorrected > 0)
            warn.Add($"Erros não corrigidos: {r.ReadErrUncorrected ?? 0} de leitura e {r.WriteErrUncorrected ?? 0} de escrita.");

        DiskVerdict v = crit.Count > 0 ? DiskVerdict.Critical
                      : warn.Count > 0 ? DiskVerdict.Warning
                      : anyData ? DiskVerdict.Good : DiskVerdict.Unknown;

        var reasons = crit.Concat(warn).ToList();
        if (reasons.Count == 0)
            reasons.Add(v == DiskVerdict.Good
                ? "Nenhum problema encontrado nas leituras disponíveis."
                : "Este disco não informa dados de saúde (comum em pendrives e alguns HDs externos).");

        string kind = r.Media.Length > 0 ? r.Media : (isSsd ? "SSD" : "");
        var meta = new[] { kind, r.Bus, FmtSize(r.Size), r.Letters.Length > 0 ? "Unidades: " + r.Letters : "" }
                   .Where(x => !string.IsNullOrEmpty(x));

        var metrics = new List<KeyValuePair<string, string>>();
        void M(string k, string? val) { if (val != null) metrics.Add(new(k, val)); }
        M("Temperatura", r.Temp is double tt ? $"{tt:0} °C" + (r.TempMax is double tm && tm > 0 ? $" (máx. registrado {tm:0})" : "") : null);
        if (r.Wear is double wr) { M("Desgaste", $"{wr:0}%"); M("Vida útil restante", $"{Math.Max(0, 100 - wr):0}%"); }
        M("Horas ligado", r.PowerOnHours is long h ? $"{h:N0} h ({h / 24.0:N0} dias)" : null);
        M("Ciclos liga/desliga", r.StartStop is long ss ? $"{ss:N0}" : null);
        M("Erros de leitura", r.ReadErr is long re ? $"{re:N0}" + (r.ReadErrUncorrected is long ru && ru > 0 ? $" ({ru:N0} não corrigidos)" : "") : null);
        M("Erros de escrita", r.WriteErr is long we ? $"{we:N0}" + (r.WriteErrUncorrected is long wu && wu > 0 ? $" ({wu:N0} não corrigidos)" : "") : null);
        M("Total gravado", r.WrittenGb is double wg && wg > 0 ? $"{wg:N0} GB" : null);
        M("Total lido", r.ReadGb is double rg && rg > 0 ? $"{rg:N0} GB" : null);
        M("Falha prevista (S.M.A.R.T.)", r.PredictFail is bool pf ? (pf ? "SIM" : "Não") : null);
        M("Saúde segundo o Windows", r.Health switch { 0 => "Saudável", 1 => "Atenção", 2 => "Não saudável", _ => null });
        M("Firmware", r.Firmware.Length > 0 ? r.Firmware : null);

        return new DiskHealthCard
        {
            Index = r.Index,
            Title = r.Model,
            Meta = string.Join(" · ", meta),
            Serial = r.Serial,
            Verdict = isUsb && !anyData ? DiskVerdict.Unknown : v,
            Reasons = string.Join(" ", reasons),
            Metrics = metrics,
        };
    }

    private static string FmtSize(long b)
    {
        double v = b; string[] u = { "B", "KB", "MB", "GB", "TB" }; int i = 0;
        while (v >= 1000 && i < u.Length - 1) { v /= 1000; i++; }
        return b > 0 ? $"{v:0.#} {u[i]}" : "";
    }

    internal sealed record NvmeSmartLog(
        byte CriticalWarning,
        double? CompositeTempC,
        byte AvailableSpare,
        byte PercentageUsed,
        double ReadGb,
        double WrittenGb,
        long PowerOnHours,
        long UnsafeShutdowns,
        long MediaErrors);

    internal static NvmeSmartLog? ParseNvmeHealthLog(ReadOnlySpan<byte> log)
    {
        if (log.Length < 176) return null;
        byte warn = log[0];
        ushort kelvin = BinaryPrimitives.ReadUInt16LittleEndian(log.Slice(1, 2));
        double? tempC = kelvin is >= 200 and <= 450 ? Math.Round(kelvin - 273.15, 1) : null;
        byte spare = log[3];
        byte used = log[5];
        UInt128 duRead = BinaryPrimitives.ReadUInt128LittleEndian(log.Slice(32, 16));
        UInt128 duWrite = BinaryPrimitives.ReadUInt128LittleEndian(log.Slice(48, 16));
        UInt128 poh = BinaryPrimitives.ReadUInt128LittleEndian(log.Slice(128, 16));
        UInt128 unsafeSh = BinaryPrimitives.ReadUInt128LittleEndian(log.Slice(144, 16));
        UInt128 mediaErr = BinaryPrimitives.ReadUInt128LittleEndian(log.Slice(160, 16));

        const double DataUnitToGb = 512_000.0 / 1_000_000_000.0;
        static long ClampI64(UInt128 v) => v > (UInt128)long.MaxValue ? long.MaxValue : (long)v;
        return new NvmeSmartLog(
            warn, tempC, spare, used,
            (double)duRead * DataUnitToGb,
            (double)duWrite * DataUnitToGb,
            ClampI64(poh),
            ClampI64(unsafeSh),
            ClampI64(mediaErr));
    }

    private static Dictionary<int, NvmeSmartLog>? TryReadNvmeFromAgent()
    {
        if (!AgentClient.IsPipePresent()) return null;
        try
        {
            var resp = Task.Run(() => AgentClient.ReadNvmeHealthAsync(timeoutMs: 1200)).GetAwaiter().GetResult();
            if (resp is { Ok: true, Data: { Length: > 0 } json })
                return ParseAgentNvmeJson(json);
        }
        catch (Exception ex) { AppLog.Debug("nvme-agent", ex); }
        return null;
    }

    internal static Dictionary<int, NvmeSmartLog> ParseAgentNvmeJson(string json)
    {
        var map = new Dictionary<int, NvmeSmartLog>();
        if (string.IsNullOrWhiteSpace(json)) return map;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return map;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("driveIndex", out var idxEl) || !idxEl.TryGetInt32(out int idx))
                    continue;
                byte warn = item.TryGetProperty("criticalWarning", out var wEl) && wEl.TryGetByte(out byte wb) ? wb : (byte)0;
                double? tempC = item.TryGetProperty("tempC", out var tEl) && tEl.ValueKind == JsonValueKind.Number && tEl.TryGetDouble(out double td) ? td : null;
                byte spare = item.TryGetProperty("availableSparePct", out var sEl) && sEl.TryGetByte(out byte sb) ? sb : (byte)100;
                byte used = item.TryGetProperty("percentageUsed", out var uEl) && uEl.TryGetByte(out byte ub) ? ub : (byte)0;
                double readGb = item.TryGetProperty("readGb", out var rEl) && rEl.TryGetDouble(out double rg) ? rg : 0;
                double writtenGb = item.TryGetProperty("writtenGb", out var wrEl) && wrEl.TryGetDouble(out double wg) ? wg : 0;
                long poh = item.TryGetProperty("powerOnHours", out var pEl) && pEl.TryGetInt64(out long ph) ? ph : 0;
                long unsafeSh = item.TryGetProperty("unsafeShutdowns", out var usEl) && usEl.TryGetInt64(out long us) ? us : 0;
                long mediaErr = item.TryGetProperty("mediaErrors", out var mEl) && mEl.TryGetInt64(out long me) ? me : 0;

                map[idx] = new NvmeSmartLog(warn, tempC, spare, used, readGb, writtenGb, poh, unsafeSh, mediaErr);
            }
        }
        catch (JsonException ex) { AppLog.Debug("nvme-json", ex); }
        return map;
    }

    internal static unsafe NvmeSmartLog? TryReadNvmeSmart(int physicalDriveIndex)
    {
        const uint GenericRead = 0x80000000, ShareReadWrite = 3, OpenExisting = 3;
        const uint IoctlStorageQueryProperty = 0x002D1400;
        const int HeaderBytes = 8 + 40; // STORAGE_PROPERTY_QUERY (8) + STORAGE_PROTOCOL_SPECIFIC_DATA (40)
        const int LogBytes = 512;

        using SafeFileHandle h = CreateFile($@"\\.\PhysicalDrive{physicalDriveIndex}", GenericRead, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;

        byte[] buf = new byte[HeaderBytes + LogBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 49);       // StorageDeviceProtocolSpecificProperty
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), 0);        // PropertyStandardQuery
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), 3);        // ProtocolTypeNvme
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12, 4), 2);       // NVMeDataTypeLogPage
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16, 4), 0x02);    // SMART / Health Information Log
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(20, 4), 0);       // SubValue (Global)
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(24, 4), 40);      // ProtocolDataOffset (from STORAGE_PROTOCOL_SPECIFIC_DATA)
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(28, 4), LogBytes);// ProtocolDataLength

        fixed (byte* p = buf)
        {
            if (!DeviceIoControl(h, IoctlStorageQueryProperty, p, (uint)buf.Length, p, (uint)buf.Length, out uint ret, IntPtr.Zero))
                return null;
            if (ret < HeaderBytes + 176) return null;
            uint dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
            uint dataLength = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(28, 4));
            int start = checked((int)(8 + dataOffset));
            if (dataLength < 176 || start + (int)dataLength > buf.Length) return null;
            return ParseNvmeHealthLog(buf.AsSpan(start, (int)dataLength));
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern unsafe bool DeviceIoControl(SafeFileHandle hDevice, uint ioControlCode, void* inBuffer, uint inBufferSize, void* outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);
}
