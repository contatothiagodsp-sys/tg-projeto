using System.Runtime.InteropServices;

namespace ThgOptimization;

/// <summary>Enumera adaptadores via DXGI (VRAM real, sem o limite de 4 GB do WMI) e testa o feature level do Direct3D 12.</summary>
internal static class Dxgi
{
    public record Adapter(string Description, uint VendorId, uint DeviceId,
                          ulong DedicatedVideo, ulong DedicatedSystem, ulong SharedSystem, string? FeatureLevel);

    public static List<Adapter> Enumerate()
    {
        var list = new List<Adapter>();
        try
        {
            var iid = typeof(IDXGIFactory1).GUID;
            if (CreateDXGIFactory1(ref iid, out var factory) < 0) return list;
            try
            {
                for (uint i = 0; factory.EnumAdapters1(i, out var a) == 0; i++)
                {
                    try
                    {
                        if (a.GetDesc1(out var d) == 0 && (d.Flags & 2) == 0) // ignora o adaptador de software (WARP)
                            list.Add(new Adapter(d.Description, d.VendorId, d.DeviceId,
                                                 d.DedicatedVideoMemory, d.DedicatedSystemMemory, d.SharedSystemMemory,
                                                 FeatureLevel(a)));
                    }
                    finally { Marshal.ReleaseComObject(a); }
                }
            }
            finally { Marshal.ReleaseComObject(factory); }
        }
        catch (Exception ex) { Infrastructure.AppLog.Debug("dxgi", ex); }
        return list;
    }

    /// <summary>Indica se a pilha DXGI/DWM suporta Flip com tearing (necessário para VRR sem V-Sync com latência mínima).</summary>
    public static bool SupportsVrrTearing()
    {
        try
        {
            var iid = typeof(IDXGIFactory1).GUID;
            if (CreateDXGIFactory1(ref iid, out var factory) < 0) return false;
            try
            {
                if (factory is IDXGIFactory5 f5)
                {
                    int hr = f5.CheckFeatureSupport(0 /* DXGI_FEATURE_PRESENT_ALLOW_TEARING */, out int allow, sizeof(int));
                    return hr >= 0 && allow != 0;
                }
                return false;
            }
            finally { Marshal.ReleaseComObject(factory); }
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Debug("dxgi", ex);
            return false;
        }
    }

    /// <summary>Maior feature level aceito. Com ppDevice nulo o D3D12 só testa, sem criar o dispositivo.</summary>
    private static string? FeatureLevel(IDXGIAdapter1 adapter)
    {
        var iid = new Guid("189819f1-1db6-4b57-be54-1821339b85f7"); // ID3D12Device
        (int Level, string Name)[] levels =
        {
            (0xc200, "12_2"), (0xc100, "12_1"), (0xc000, "12_0"), (0xb100, "11_1"), (0xb000, "11_0")
        };
        try
        {
            foreach (var (level, name) in levels)
                if (D3D12CreateDevice(adapter, level, ref iid, IntPtr.Zero) >= 0) return name;
        }
        catch (Exception ex) { Infrastructure.AppLog.Debug("dxgi", ex); }
        return null;
    }

    [DllImport("dxgi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IDXGIFactory1 factory);

    [DllImport("d3d12.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D3D12CreateDevice([MarshalAs(UnmanagedType.IUnknown)] object adapter,
                                                int minimumFeatureLevel, ref Guid riid, IntPtr device);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    // Só os slots da vtable importam; métodos não usados ficam como marcadores na ordem correta.
    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();          // IDXGIObject
        void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain();
        void CreateSoftwareAdapter();                                                                            // IDXGIFactory
        [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);                                  // IDXGIFactory1
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();          // IDXGIObject
        void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();                                        // IDXGIAdapter
        [PreserveSig] int GetDesc1(out AdapterDesc1 desc);                                                       // IDXGIAdapter1
    }

    [ComImport, Guid("7632e1f5-ee65-4dca-87fd-84cd75f8838d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory5
    {
        // IDXGIObject (4) + IDXGIFactory (5) + IDXGIFactory1 (2) + IDXGIFactory2 (14) + IDXGIFactory3 (1) + IDXGIFactory4 (3) = 29 slots before CheckFeatureSupport
        void S01(); void S02(); void S03(); void S04();
        void S05(); void S06(); void S07(); void S08(); void S09();
        void S10(); void S11();
        void S12(); void S13(); void S14(); void S15(); void S16(); void S17(); void S18(); void S19(); void S20(); void S21(); void S22(); void S23(); void S24(); void S25();
        void S26();
        void S27(); void S28(); void S29();
        [PreserveSig] int CheckFeatureSupport(int feature, out int featureSupportData, int featureSupportDataSize);
    }
}
