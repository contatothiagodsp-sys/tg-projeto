using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Power;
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
            Guid* ptr = null;
            if (PInvoke.PowerGetActiveScheme(default, &ptr) != WIN32_ERROR.ERROR_SUCCESS || ptr == null) return null;
            try { return (*ptr).ToString(); }
            finally { PInvoke.LocalFree((HLOCAL)ptr); }
        }
        catch { return null; }
    }

    /// <summary>Ativa um plano de energia direto via API nativa.</summary>
    public static bool SetActiveScheme(string scheme)
    {
        try
        {
            if (!Guid.TryParse(scheme, out var g)) return false;
            return PInvoke.PowerSetActiveScheme(default, &g) == WIN32_ERROR.ERROR_SUCCESS;
        }
        catch { return false; }
    }

    /// <summary>Cria uma cópia de um plano modelo e devolve o novo GUID em minúsculas.</summary>
    public static string? DuplicateScheme(string srcScheme)
    {
        try
        {
            if (!Guid.TryParse(srcScheme, out var src)) return null;
            Guid* dst = null;
            if (PInvoke.PowerDuplicateScheme(default, &src, &dst) != WIN32_ERROR.ERROR_SUCCESS || dst == null) return null;
            try { return (*dst).ToString(); }
            finally { PInvoke.LocalFree((HLOCAL)dst); }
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
                ? PInvoke.PowerReadDCValueIndex(default, &g, &sg, &st, &v)
                : (uint)PInvoke.PowerReadACValueIndex(default, &g, &sg, &st, &v);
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
                ? PInvoke.PowerWriteDCValueIndex(default, &g, &sg, &st, value)
                : (uint)PInvoke.PowerWriteACValueIndex(default, &g, &sg, &st, value);
            if (r != 0) return false;
            if (applyIfActive && active != null && string.Equals(s, active, StringComparison.OrdinalIgnoreCase))
                PInvoke.PowerSetActiveScheme(default, &g);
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
            // Estrutura dos metadados oficiais: o campo AoAc (S0 Low Power Idle) no lugar do byte 20 contado à mão.
            SYSTEM_POWER_CAPABILITIES caps;
            var st = PInvoke.CallNtPowerInformation(POWER_INFORMATION_LEVEL.SystemPowerCapabilities, null, 0, &caps, (uint)sizeof(SYSTEM_POWER_CAPABILITIES));
            if (st.SeverityCode != NTSTATUS.Severity.Success) return null;
            return caps.AoAc;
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
                uint size = (uint)sizeof(Guid);
                var r = PInvoke.PowerEnumerate(default, null, null, POWER_DATA_ACCESSOR.ACCESS_SCHEME, i, (byte*)&g, &size);
                if (r == WIN32_ERROR.ERROR_NO_MORE_ITEMS) break;
                if (r != WIN32_ERROR.ERROR_SUCCESS) return null;
                list.Add((g.ToString(), FriendlyName(g)));
            }
            return list.Count > 0 ? list : null;
        }
        catch { return null; }
    }

    private static string FriendlyName(Guid g)
    {
        uint size = 0;
        var probe = PInvoke.PowerReadFriendlyName(default, &g, null, null, null, &size);
        if ((probe != WIN32_ERROR.ERROR_SUCCESS && probe != WIN32_ERROR.ERROR_MORE_DATA) || size == 0) return "";
        var buf = new byte[size];
        fixed (byte* pb = buf)
            if (PInvoke.PowerReadFriendlyName(default, &g, null, null, pb, &size) != WIN32_ERROR.ERROR_SUCCESS) return "";
        string name = Encoding.Unicode.GetString(buf).TrimEnd('\0');
        // Planos de fábrica guardam o nome como recurso ("@%SystemRoot%\system32\powrprof.dll,-14"): resolve na língua do Windows.
        if (name.StartsWith('@'))
        {
            Span<char> outBuf = stackalloc char[256];
            if (PInvoke.SHLoadIndirectString(name, outBuf).Succeeded)
            {
                int nul = outBuf.IndexOf('\0');
                name = new string(nul >= 0 ? outBuf[..nul] : outBuf);
            }
        }
        return name;
    }

    // Fora dos metadados do Windows (não documentadas): continuam declaradas à mão.
    [DllImport("powrprof.dll")] private static extern uint PowerGetActualOverlayScheme(out Guid actualOverlayGuid);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveOverlayScheme(ref Guid overlaySchemeGuid);
}
