using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.System.SystemInformation;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Leituras nativas de sistema operacional, placa-mãe/BIOS, CPU, memória e driver de vídeo via Win32 e Registro,
/// evitando consultas WMI lentas (COM/WmiPrvSE) na abertura e em caminhos quentes.
/// </summary>
public static partial class NativeSystemInfo
{
    public readonly record struct MemoryStatus(ulong TotalPhys, ulong AvailPhys, ulong TotalPageFile, ulong AvailPageFile);

    public readonly record struct OsInfo(string Caption, string Version, string Build, string Architecture);

    public readonly record struct BoardBiosInfo(
        string BoardMaker,
        string BoardModel,
        string BoardVersion,
        string BiosMaker,
        string BiosVersion,
        string BiosDate);

    public readonly record struct GpuDriverEntry(string Name, string Version);

    public readonly record struct CpuNativeInfo(string? Name, int? BaseClockMhz, int PhysicalCores, int LogicalProcessors);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    /// <summary>Estado atual da RAM física e virtual (arquivo de paginação) via Win32 GlobalMemoryStatusEx.</summary>
    public static MemoryStatus? ReadMemoryStatus()
    {
        try
        {
            var ms = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref ms) || ms.ullTotalPhys == 0) return null;
            return new MemoryStatus(ms.ullTotalPhys, ms.ullAvailPhys, ms.ullTotalPageFile, ms.ullAvailPageFile);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            AppLog.Debug("sistema", ex);
            return null;
        }
    }

    /// <summary>Normaliza o ProductName do registro quando o Windows 11 ainda se declara como Windows 10.</summary>
    internal static string NormalizeWindowsCaption(string? productName, int build)
    {
        string raw = productName?.Trim() ?? "";
        if (raw.Length == 0) return build >= 22000 ? "Windows 11" : "Windows 10";
        if (build >= 22000 && raw.Contains("Windows 10", StringComparison.OrdinalIgnoreCase))
            raw = raw.Replace("Windows 10", "Windows 11", StringComparison.OrdinalIgnoreCase);
        return raw;
    }

    /// <summary>Informações do Windows pelo Registro, sem consultar Win32_OperatingSystem.</summary>
    public static OsInfo? ReadOsInfo()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (k == null) return null;

            string buildStr = RegStr(k, "CurrentBuildNumber") ?? RegStr(k, "CurrentBuild") ?? "";
            if (!int.TryParse(buildStr, out int buildNum) || buildNum <= 0)
                buildNum = Environment.OSVersion.Version.Build;

            string caption = NormalizeWindowsCaption(RegStr(k, "ProductName"), buildNum);
            int major = k.GetValue("CurrentMajorVersionNumber") is int maj ? maj : Environment.OSVersion.Version.Major;
            int minor = k.GetValue("CurrentMinorVersionNumber") is int min ? min : Environment.OSVersion.Version.Minor;
            string version = $"{major}.{minor}.{buildNum}";
            if (RegStr(k, "DisplayVersion") is { Length: > 0 } disp) version = $"{version} ({disp})";

            string build = k.GetValue("UBR") is int ubr ? $"{buildNum}.{ubr}" : buildNum.ToString();
            string arch = RuntimeInformation.OSArchitecture switch
            {
                Architecture.X64 => "64 bits",
                Architecture.Arm64 => "ARM64",
                Architecture.X86 => "32 bits",
                var a => a.ToString()
            };
            return new OsInfo(caption, version, build, arch);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Debug("sistema", ex);
            return null;
        }
    }

    /// <summary>Placa-mãe e BIOS pelo Registro (SMBIOS exposto pelo kernel em HARDWARE\DESCRIPTION\System\BIOS).</summary>
    public static BoardBiosInfo? ReadMotherboardAndBios()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            if (k == null) return null;

            string boardMaker = RegStr(k, "BaseBoardManufacturer") ?? "";
            string boardModel = RegStr(k, "BaseBoardProduct") ?? "";
            string boardVer = RegStr(k, "BaseBoardVersion") ?? "";
            string biosMaker = RegStr(k, "BIOSVendor") ?? "";
            string biosVer = RegStr(k, "BIOSVersion") ?? "";
            string biosDate = RegStr(k, "BIOSReleaseDate") ?? "";

            if (boardMaker.Length == 0 && boardModel.Length == 0 && biosVer.Length == 0) return null;
            return new BoardBiosInfo(boardMaker, boardModel, boardVer, biosMaker, biosVer, biosDate);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Debug("sistema", ex);
            return null;
        }
    }

    /// <summary>Nome do processador pelo Registro, sem consultar Win32_Processor.</summary>
    public static string? ReadCpuName()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string? name = RegStr(k, "ProcessorNameString");
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Debug("sistema", ex);
            return null;
        }
    }

    /// <summary>Clock nominal do processador pelo Registro (~MHz), sem consultar Win32_Processor.</summary>
    public static int? ReadCpuClockMhz()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return k?.GetValue("~MHz") is int mhz && mhz > 0 ? mhz : null;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Debug("sistema", ex);
            return null;
        }
    }

    /// <summary>Contagem de núcleos físicos e processadores lógicos via Win32 GetLogicalProcessorInformationEx.</summary>
    public static unsafe (int PhysicalCores, int LogicalProcessors) ReadCpuTopology()
    {
        try
        {
            uint len = 0;
            PInvoke.GetLogicalProcessorInformationEx(LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorCore, null, &len);
            if (len == 0) return (0, Environment.ProcessorCount);
            byte* buf = (byte*)NativeMemory.Alloc(len);
            try
            {
                if (!PInvoke.GetLogicalProcessorInformationEx(LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorCore, (SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX*)buf, &len))
                    return (0, Environment.ProcessorCount);
                int physical = 0, logical = 0;
                for (uint off = 0; off + 8 <= len;)
                {
                    var entry = (SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX*)(buf + off);
                    uint size = entry->Size;
                    if (size < 8 || off + size > len) break;
                    if (entry->Relationship == LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorCore)
                    {
                        physical++;
                        ushort groups = entry->Anonymous.Processor.GroupCount;
                        for (int g = 0; g < groups; g++)
                            logical += BitOperations.PopCount((ulong)entry->Anonymous.Processor.GroupMask[g].Mask);
                    }
                    off += size;
                }
                return (physical, logical > 0 ? logical : Environment.ProcessorCount);
            }
            finally { NativeMemory.Free(buf); }
        }
        catch (Exception ex)
        {
            AppLog.Debug("sistema", ex);
            return (0, Environment.ProcessorCount);
        }
    }

    /// <summary>Nome, clock e contagem de núcleos/threads da CPU via Registro e API nativa.</summary>
    public static CpuNativeInfo ReadCpuInfo()
    {
        var (phys, log) = ReadCpuTopology();
        return new CpuNativeInfo(ReadCpuName(), ReadCpuClockMhz(), phys, log);
    }

    /// <summary>Tempo desde a inicialização do sistema via Environment.TickCount64.</summary>
    public static TimeSpan ReadUptime() => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>Fabricante do sistema/notebook pelo Registro (SMBIOS), sem consultar Win32_ComputerSystem.</summary>
    public static string? ReadSystemManufacturer()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            string? maker = RegStr(k, "SystemManufacturer");
            return string.IsNullOrWhiteSpace(maker) ? null : maker;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Debug("sistema", ex);
            return null;
        }
    }

    /// <summary>Modelo do sistema/notebook pelo Registro (SMBIOS), sem consultar Win32_ComputerSystem.</summary>
    public static string? ReadSystemModel()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            string? model = RegStr(k, "SystemProductName");
            return string.IsNullOrWhiteSpace(model) ? null : model;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Debug("sistema", ex);
            return null;
        }
    }

    private const string DisplayClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    /// <summary>Lista os drivers de adaptadores de vídeo instalados no Registro (exclui Microsoft Basic).</summary>
    public static IReadOnlyList<GpuDriverEntry> ReadGpuDrivers()
    {
        var list = new List<GpuDriverEntry>();
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(DisplayClassKey);
            if (cls == null) return list;

            foreach (string subName in cls.GetSubKeyNames())
            {
                if (!IsNumericSubKey(subName)) continue;
                try
                {
                    using var sub = cls.OpenSubKey(subName);
                    string? name = RegStr(sub, "DriverDesc");
                    string? ver = RegStr(sub, "DriverVersion");
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(ver)) continue;
                    if (name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new GpuDriverEntry(name, ver));
                }
                catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException) { }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            AppLog.Debug("gpu", ex);
        }
        return list;
    }

    internal static string? SelectPrimaryGpuDriver(IReadOnlyList<GpuDriverEntry> entries)
    {
        string? best = null;
        foreach (var e in entries)
        {
            if (string.IsNullOrWhiteSpace(e.Version)) continue;
            if (e.Name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase)) continue;
            if (best == null
                || e.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                || e.Name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase)
                || e.Name.Contains("Arc", StringComparison.OrdinalIgnoreCase))
            {
                best = e.Version;
            }
        }
        return best;
    }

    internal static string? MatchGpuDriver(IReadOnlyList<GpuDriverEntry> entries, string adapterName)
    {
        if (string.IsNullOrWhiteSpace(adapterName)) return null;
        foreach (var e in entries)
        {
            if (e.Name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase)) continue;
            if (adapterName.Contains(e.Name, StringComparison.OrdinalIgnoreCase)
                || e.Name.Contains(adapterName, StringComparison.OrdinalIgnoreCase))
            {
                return e.Version;
            }
        }
        return null;
    }

    public static string? FindPrimaryGpuDriverVersion() => SelectPrimaryGpuDriver(ReadGpuDrivers());

    public static string? FindGpuDriverVersion(string adapterName) => MatchGpuDriver(ReadGpuDrivers(), adapterName);

    private static bool IsNumericSubKey(string name)
    {
        if (name.Length != 4) return false;
        foreach (char c in name) if (c is < '0' or > '9') return false;
        return true;
    }

    private static string? RegStr(RegistryKey? key, string valueName)
    {
        object? raw = key?.GetValue(valueName);
        if (raw is string s) return s.Trim();
        if (raw is string[] arr && arr.Length > 0) return string.Join(" ", arr).Trim();
        return null;
    }
}
