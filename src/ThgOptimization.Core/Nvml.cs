using System.Runtime.InteropServices;
using System.Text;

namespace ThgOptimization;

/// <summary>P/Invoke mínimo da NVML (nvml.dll, instalada junto com o driver NVIDIA).</summary>
internal static class Nvml
{
    private const string Dll = "nvml.dll";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct PciInfo
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)] public string BusIdLegacy;
        public uint Domain, Bus, Device;
        public uint PciDeviceId;    // (device << 16) | vendor
        public uint PciSubSystemId; // (subsys << 16) | subvendor
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string BusId;
    }

    public struct Memory { public ulong Total, Free, Used; } // mesmo layout de nvmlBAR1Memory_t
    public struct Utilization { public uint Gpu, Memory; }

    /// <summary>Offset de clock por P-state, da API que substituiu nvmlDeviceSetGpcClkVfOffset nos drivers novos.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct nvmlClockOffset_v1_t
    {
        public uint version;
        public int type, pstate, clockOffsetMHz, minClockOffsetMHz, maxClockOffsetMHz;
    }

    /// <summary>NVML_STRUCT_VERSION(ClockOffset, 1): tamanho da struct nos bits baixos, versão a partir do bit 24.</summary>
    private const uint ClockOffsetV1 = 24u | (1u << 24);
    private const int PState0 = 0;

    public const int ClockGraphics = 0, ClockSm = 1, ClockMem = 2, ClockVideo = 3;

    private const DllImportSearchPath NvmlPaths = DllImportSearchPath.System32;

    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll, EntryPoint = "nvmlInit_v2")] private static extern int nvmlInit();
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll, EntryPoint = "nvmlDeviceGetCount_v2")] private static extern int nvmlDeviceGetCount(out uint count);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] private static extern int nvmlDeviceGetHandleByIndex(uint index, out IntPtr device);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll, EntryPoint = "nvmlDeviceGetPciInfo_v3")] private static extern int nvmlDeviceGetPciInfo(IntPtr device, out PciInfo pci);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll, CharSet = CharSet.Ansi)] private static extern int nvmlDeviceGetVbiosVersion(IntPtr device, StringBuilder version, uint length);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll, CharSet = CharSet.Ansi)] private static extern int nvmlSystemGetDriverVersion(StringBuilder version, uint length);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll, EntryPoint = "nvmlSystemGetCudaDriverVersion_v2")] private static extern int nvmlSystemGetCudaDriverVersion(out int version);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Memory memory);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetBAR1MemoryInfo(IntPtr device, out Memory bar1);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetMemoryBusWidth(IntPtr device, out uint width);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetNumGpuCores(IntPtr device, out uint cores);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetCudaComputeCapability(IntPtr device, out int major, out int minor);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetMaxPcieLinkGeneration(IntPtr device, out uint gen);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetMaxPcieLinkWidth(IntPtr device, out uint width);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetCurrPcieLinkGeneration(IntPtr device, out uint gen);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetCurrPcieLinkWidth(IntPtr device, out uint width);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetMaxClockInfo(IntPtr device, int type, out uint mhz);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetPowerManagementDefaultLimit(IntPtr device, out uint mw);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint mw);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetPowerManagementLimitConstraints(IntPtr device, out uint minMw, out uint maxMw);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint mw);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetPerformanceState(IntPtr device, out int pstate);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong reasons);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetEncoderUtilization(IntPtr device, out uint util, out uint periodUs);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetDecoderUtilization(IntPtr device, out uint util, out uint periodUs);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization util);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceSetPowerManagementLimit(IntPtr device, uint mw);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceSetGpuLockedClocks(IntPtr device, uint minMhz, uint maxMhz);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceResetGpuLockedClocks(IntPtr device);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetGpcClkVfOffset(IntPtr device, out int offset);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceSetGpcClkVfOffset(IntPtr device, int offset);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetClockOffsets(IntPtr device, ref nvmlClockOffset_v1_t info);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceSetClockOffsets(IntPtr device, ref nvmlClockOffset_v1_t info);
    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint celsius);

    private static readonly object InitGate = new();
    private static bool? _ok;

    /// <summary>Inicializa uma única vez (thread-safe); false se não houver driver NVIDIA.</summary>
    public static bool Available
    {
        get
        {
            if (_ok is bool ready) return ready;
            lock (InitGate)
            {
                _ok ??= Call(() => nvmlInit());
                return _ok.Value;
            }
        }
    }

    /// <summary>Encerra a sessão NVML quando inicializada, liberando recursos nativos ao fechar o app.</summary>
    public static void Shutdown()
    {
        lock (InitGate)
        {
            if (_ok == true)
            {
                try { nvmlShutdown(); }
                catch (DllNotFoundException) { /* biblioteca nativa opcional ausente */ }
                catch (EntryPointNotFoundException) { /* função nativa ausente nesta versão do driver */ }
            }
            _ok = null;
        }
    }

    [DefaultDllImportSearchPaths(NvmlPaths), DllImport(Dll)] private static extern int nvmlShutdown();

    /// <summary>Executa uma chamada NVML tolerando DLL/função ausentes (drivers antigos).</summary>
    private static bool Call(Func<int> f)
    {
        try { return f() == 0; }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    // ---- Escrita (OC): exige administrador e só vale até reiniciar o PC ----

    /// <summary>Traduz o código de retorno da NVML; null = sucesso.</summary>
    public static string? Explain(int code) => code switch
    {
        0 => null,
        3 => "o driver não permite este ajuste nesta placa",
        4 => "sem permissão (abra o tHg Optimization como administrador)",
        2 => "valor fora da faixa aceita",
        _ => $"erro NVML {code}"
    };

    public static int SetPowerLimitMw(IntPtr h, uint mw) => Raw(() => nvmlDeviceSetPowerManagementLimit(h, mw));
    public static int LockGpuClocks(IntPtr h, uint min, uint max) => Raw(() => nvmlDeviceSetGpuLockedClocks(h, min, max));
    public static int ResetGpuClocks(IntPtr h) => Raw(() => nvmlDeviceResetGpuLockedClocks(h));

    /// <summary>API nova; driver sem ela cai na antiga. Na nova, o offset vale para o P0.</summary>
    public static int SetGpcClkVfOffset(IntPtr h, int mhz)
    {
        try
        {
            var info = new nvmlClockOffset_v1_t { version = ClockOffsetV1, type = ClockGraphics, pstate = PState0, clockOffsetMHz = mhz };
            return nvmlDeviceSetClockOffsets(h, ref info);
        }
        catch (DllNotFoundException) { return 999; }
        catch (EntryPointNotFoundException) { return Raw(() => nvmlDeviceSetGpcClkVfOffset(h, mhz)); }
    }

    public static int GetGpcClkVfOffset(IntPtr h, out int mhz)
    {
        mhz = 0;
        try
        {
            var info = new nvmlClockOffset_v1_t { version = ClockOffsetV1, type = ClockGraphics, pstate = PState0 };
            int result = nvmlDeviceGetClockOffsets(h, ref info);
            if (result == 0) mhz = info.clockOffsetMHz;
            return result;
        }
        catch (DllNotFoundException) { return 999; }
        catch (EntryPointNotFoundException) { /* função nativa ausente nesta versão do driver */ }
        int v = 0;
        int code = Raw(() => nvmlDeviceGetGpcClkVfOffset(h, out v));
        mhz = v;
        return code;
    }

    public static double? GpuTempC(IntPtr h) { uint v = 0; return Call(() => nvmlDeviceGetTemperature(h, 0, out v)) ? v : null; }

    private static int Raw(Func<int> f)
    {
        try { return f(); }
        catch (DllNotFoundException) { return 999; }
        catch (EntryPointNotFoundException) { return 3; }
    }

    public static List<(IntPtr Handle, PciInfo Pci)> Devices()
    {
        var list = new List<(IntPtr, PciInfo)>();
        uint n = 0;
        if (!Available || !Call(() => nvmlDeviceGetCount(out n))) return list;
        for (uint i = 0; i < n; i++)
        {
            IntPtr h = IntPtr.Zero;
            PciInfo pci = default;
            if (Call(() => nvmlDeviceGetHandleByIndex(i, out h)) && Call(() => nvmlDeviceGetPciInfo(h, out pci)))
                list.Add((h, pci));
        }
        return list;
    }

    public static string? DriverVersion()
    {
        var sb = new StringBuilder(96);
        return Call(() => nvmlSystemGetDriverVersion(sb, (uint)sb.Capacity)) ? sb.ToString() : null;
    }

    public static string? CudaVersion()
    {
        int v = 0;
        return Call(() => nvmlSystemGetCudaDriverVersion(out v)) ? $"{v / 1000}.{v % 1000 / 10}" : null;
    }

    public static string? Vbios(IntPtr h)
    {
        var sb = new StringBuilder(64);
        return Call(() => nvmlDeviceGetVbiosVersion(h, sb, (uint)sb.Capacity)) ? sb.ToString() : null;
    }

    public static Memory? MemoryInfo(IntPtr h) { Memory m = default; return Call(() => nvmlDeviceGetMemoryInfo(h, out m)) ? m : null; }
    public static Memory? Bar1(IntPtr h) { Memory m = default; return Call(() => nvmlDeviceGetBAR1MemoryInfo(h, out m)) ? m : null; }
    public static uint? BusWidth(IntPtr h) => U(h, nvmlDeviceGetMemoryBusWidth);
    public static uint? Cores(IntPtr h) => U(h, nvmlDeviceGetNumGpuCores);
    public static uint? MaxPcieGen(IntPtr h) => U(h, nvmlDeviceGetMaxPcieLinkGeneration);
    public static uint? MaxPcieWidth(IntPtr h) => U(h, nvmlDeviceGetMaxPcieLinkWidth);
    public static uint? CurPcieGen(IntPtr h) => U(h, nvmlDeviceGetCurrPcieLinkGeneration);
    public static uint? CurPcieWidth(IntPtr h) => U(h, nvmlDeviceGetCurrPcieLinkWidth);
    public static uint? PowerDefaultMw(IntPtr h) => U(h, nvmlDeviceGetPowerManagementDefaultLimit);
    public static uint? PowerLimitMw(IntPtr h) => U(h, nvmlDeviceGetEnforcedPowerLimit);
    public static uint? PowerUsageMw(IntPtr h) => U(h, nvmlDeviceGetPowerUsage);

    public static uint? MaxClock(IntPtr h, int type) { uint v = 0; return Call(() => nvmlDeviceGetMaxClockInfo(h, type, out v)) ? v : null; }
    public static uint? Clock(IntPtr h, int type) { uint v = 0; return Call(() => nvmlDeviceGetClockInfo(h, type, out v)) ? v : null; }

    public static (uint Min, uint Max)? PowerConstraintsMw(IntPtr h)
    {
        uint a = 0, b = 0;
        return Call(() => nvmlDeviceGetPowerManagementLimitConstraints(h, out a, out b)) ? (a, b) : null;
    }

    public static string? ComputeCapability(IntPtr h)
    {
        int a = 0, b = 0;
        return Call(() => nvmlDeviceGetCudaComputeCapability(h, out a, out b)) ? $"{a}.{b}" : null;
    }

    public static int? PState(IntPtr h) { int v = 0; return Call(() => nvmlDeviceGetPerformanceState(h, out v)) ? v : null; }
    public static ulong? ThrottleReasons(IntPtr h) { ulong v = 0; return Call(() => nvmlDeviceGetCurrentClocksThrottleReasons(h, out v)) ? v : null; }
    public static uint? EncoderUtil(IntPtr h) { uint v = 0; return Call(() => nvmlDeviceGetEncoderUtilization(h, out v, out _)) ? v : null; }
    public static uint? DecoderUtil(IntPtr h) { uint v = 0; return Call(() => nvmlDeviceGetDecoderUtilization(h, out v, out _)) ? v : null; }
    public static Utilization? Util(IntPtr h) { Utilization u = default; return Call(() => nvmlDeviceGetUtilizationRates(h, out u)) ? u : null; }

    private delegate int UFunc(IntPtr h, out uint v);
    private static uint? U(IntPtr h, UFunc f) { uint v = 0; return Call(() => f(h, out v)) ? v : null; }
}
