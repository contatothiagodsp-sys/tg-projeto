using System.Runtime.InteropServices;
using System.Text;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Leitura e escrita do plano de energia direto pela powrprof.dll (a mesma API que o powercfg usa por baixo), sem abrir
/// processos externos em caminhos quentes.
/// </summary>
public static unsafe class PowerApi
{
    /// <summary>GUID do plano ativo, em minúsculas (igual ao /getactivescheme).</summary>
    public static string? ActiveScheme()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0 || ptr == IntPtr.Zero) return null;
            try { return Marshal.PtrToStructure<Guid>(ptr).ToString(); }
            finally { LocalFree(ptr); }
        }
        catch { return null; }
    }

    /// <summary>Ativa um plano de energia direto via API nativa.</summary>
    public static bool SetActiveScheme(string scheme)
    {
        try
        {
            if (!Guid.TryParse(scheme, out var g)) return false;
            return PowerSetActiveScheme(IntPtr.Zero, ref g) == 0;
        }
        catch { return false; }
    }

    /// <summary>Cria uma cópia de um plano modelo e devolve o novo GUID em minúsculas.</summary>
    public static string? DuplicateScheme(string srcScheme)
    {
        try
        {
            if (!Guid.TryParse(srcScheme, out var src)) return null;
            IntPtr dst = IntPtr.Zero;
            if (PowerDuplicateScheme(IntPtr.Zero, ref src, ref dst) != 0 || dst == IntPtr.Zero) return null;
            try { return Marshal.PtrToStructure<Guid>(dst).ToString(); }
            finally { LocalFree(dst); }
        }
        catch { return null; }
    }

    /// <summary>Valor "na tomada" (AC) de uma opção. scheme null = plano ativo.</summary>
    public static int? ReadAc(string? scheme, string sub, string setting) => ReadIndex(scheme, sub, setting, dc: false);

    /// <summary>Valor "na bateria" (DC) de uma opção. scheme null = plano ativo.</summary>
    public static int? ReadDc(string? scheme, string sub, string setting) => ReadIndex(scheme, sub, setting, dc: true);

    private static int? ReadIndex(string? scheme, string sub, string setting, bool dc)
    {
        try
        {
            if ((scheme ?? ActiveScheme()) is not string s || !Guid.TryParse(s, out var g)
                || !Guid.TryParse(sub, out var sg) || !Guid.TryParse(setting, out var st)) return null;
            uint v;
            uint r = dc
                ? PowerReadDCValueIndex(IntPtr.Zero, ref g, ref sg, ref st, out v)
                : PowerReadACValueIndex(IntPtr.Zero, ref g, ref sg, ref st, out v);
            return r == 0 ? (int)v : null;
        }
        catch { return null; }
    }

    /// <summary>Grava uma opção AC (e aplica imediatamente se for o plano ativo).</summary>
    public static bool WriteAc(string? scheme, string sub, string setting, uint value, bool applyIfActive = true) =>
        WriteIndex(scheme, sub, setting, value, dc: false, applyIfActive);

    /// <summary>Grava uma opção DC (e aplica imediatamente se for o plano ativo).</summary>
    public static bool WriteDc(string? scheme, string sub, string setting, uint value, bool applyIfActive = true) =>
        WriteIndex(scheme, sub, setting, value, dc: true, applyIfActive);

    private static bool WriteIndex(string? scheme, string sub, string setting, uint value, bool dc, bool applyIfActive)
    {
        try
        {
            string? active = ActiveScheme();
            if ((scheme ?? active) is not string s || !Guid.TryParse(s, out var g)
                || !Guid.TryParse(sub, out var sg) || !Guid.TryParse(setting, out var st)) return false;
            uint r = dc
                ? PowerWriteDCValueIndex(IntPtr.Zero, ref g, ref sg, ref st, value)
                : PowerWriteACValueIndex(IntPtr.Zero, ref g, ref sg, ref st, value);
            if (r != 0) return false;
            if (applyIfActive && active != null && string.Equals(s, active, StringComparison.OrdinalIgnoreCase))
                PowerSetActiveScheme(IntPtr.Zero, ref g);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Overlay de energia atual ("Melhor desempenho", etc.) direto pela API do Windows.</summary>
    public static string? GetActiveOverlayScheme()
    {
        try { return PowerGetActualOverlayScheme(out var g) == 0 ? g.ToString() : null; }
        catch { return null; }
    }

    /// <summary>Define o overlay de energia direto pela powrprof.dll.</summary>
    public static bool SetActiveOverlayScheme(string guid)
    {
        try { return Guid.TryParse(guid, out var g) && PowerSetActiveOverlayScheme(ref g) == 0; }
        catch { return false; }
    }

    /// <summary>Detecta Modern Standby (S0 Low Power Idle) via CallNtPowerInformation(SystemPowerCapabilities), sem powercfg /a.</summary>
    public static bool? IsModernStandby()
    {
        try
        {
            // SYSTEM_POWER_CAPABILITIES tem 76 bytes; AoAc (S0 Low Power Idle) fica no byte offset 20 no Windows 10/11.
            Span<byte> caps = stackalloc byte[76];
            fixed (byte* p = caps)
            {
                int st = CallNtPowerInformation(4 /* SystemPowerCapabilities */, IntPtr.Zero, 0, p, (uint)caps.Length);
                if (st != 0) return null;
                return caps[20] != 0;
            }
        }
        catch { return null; }
    }

    /// <summary>Planos existentes: GUID e nome traduzido (igual ao /list).</summary>
    public static List<(string Guid, string Name)>? Schemes()
    {
        try
        {
            var list = new List<(string, string)>();
            for (uint i = 0; ; i++)
            {
                var g = Guid.Empty;
                uint size = (uint)Marshal.SizeOf<Guid>();
                uint r = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, i, ref g, ref size);
                if (r == ErrorNoMoreItems) break;
                if (r != 0) return null;
                list.Add((g.ToString(), FriendlyName(g)));
            }
            return list.Count > 0 ? list : null;
        }
        catch { return null; }
    }

    private static string FriendlyName(Guid g)
    {
        uint size = 0;
        uint probe = PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, null, ref size);
        if ((probe != 0 && probe != ErrorMoreData) || size == 0) return "";
        var buf = new byte[size];
        if (PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, buf, ref size) != 0) return "";
        string name = Encoding.Unicode.GetString(buf).TrimEnd('\0');
        // Planos de fábrica guardam o nome como recurso ("@%SystemRoot%\system32\powrprof.dll,-14"): resolve na língua do Windows.
        if (name.StartsWith('@'))
        {
            Span<char> outBuf = stackalloc char[256];
            fixed (char* dst = outBuf)
                if (SHLoadIndirectString(name, dst, outBuf.Length, IntPtr.Zero) == 0)
                {
                    int nul = outBuf.IndexOf('\0');
                    name = new string(nul >= 0 ? outBuf[..nul] : outBuf);
                }
        }
        return name;
    }

    private const uint AccessScheme = 16, ErrorMoreData = 234, ErrorNoMoreItems = 259;

    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);
    [DllImport("powrprof.dll")] private static extern uint PowerDuplicateScheme(IntPtr rootPowerKey, ref Guid sourceSchemeGuid, ref IntPtr destinationSchemeGuid);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid powerSettingGuid, out uint acValueIndex);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid powerSettingGuid, out uint dcValueIndex);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid powerSettingGuid, uint acValueIndex);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid, ref Guid powerSettingGuid, uint dcValueIndex);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActualOverlayScheme(out Guid actualOverlayGuid);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveOverlayScheme(ref Guid overlaySchemeGuid);
    [DllImport("powrprof.dll")] private static extern int CallNtPowerInformation(int informationLevel, IntPtr inputBuffer, uint inputBufferLength, byte* outputBuffer, uint outputBufferLength);
    [DllImport("powrprof.dll")] private static extern uint PowerEnumerate(IntPtr rootPowerKey, IntPtr schemeGuid, IntPtr subGroupGuid, uint accessFlags, uint index, ref Guid buffer, ref uint bufferSize);
    [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subGroupGuid, IntPtr powerSettingGuid, byte[]? buffer, ref uint bufferSize);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int SHLoadIndirectString(string source, char* outBuf, int outBufSize, IntPtr reserved);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
}
