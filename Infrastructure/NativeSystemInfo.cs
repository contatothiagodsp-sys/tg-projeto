using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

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
