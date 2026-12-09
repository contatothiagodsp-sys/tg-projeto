using System.Runtime.InteropServices;

namespace ThgOptimization;

/// <summary>
/// Ponte opcional para o AMD Display Library X (amdadlx64.dll) instalada pelo Adrenalin.
/// Todas as sondagens degradam silenciosamente para false/null quando a DLL oficial não está presente.
/// </summary>
public static partial class AmdAdlxBridge
{
    private static readonly Lock InitGate = new();
    private static bool _probed;
    private static IntPtr _dll;

    public static bool IsAvailable
    {
        get
        {
            lock (InitGate)
            {
                if (_probed) return _dll != IntPtr.Zero;
                _probed = true;
                try { NativeLibrary.TryLoad("amdadlx64.dll", typeof(AmdAdlxBridge).Assembly, DllImportSearchPath.System32, out _dll); }
                catch { _dll = IntPtr.Zero; }
                return _dll != IntPtr.Zero;
            }
        }
    }

    /// <summary>
    /// Consulta se FreeSync está disponível/ativo (leitura complementar às chaves do driver AMD quando ADLX está presente).
    /// </summary>
    public static bool TryGetFreeSyncEnabled(out bool supported, out bool enabled)
    {
        supported = false;
        enabled = false;
        if (!IsAvailable) return false;
        try
        {
            // Mantém contrato seguro sem vtable C++ instável: verifica se ADLX carregou e consulta chaves FreeSync do driver AMD.
            using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls == null) return false;
            foreach (string sub in cls.GetSubKeyNames())
            {
                if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
                using var k = cls.OpenSubKey(sub);
                if (k?.GetValue("DAL2_FREESYNC_CAP") is byte[] cap && cap.Length > 0 && cap[0] != 0)
                    supported = true;
                if (k?.GetValue("DAL2_FREESYNC") is byte[] fs && fs.Length > 0 && fs[0] != 0)
                    enabled = true;
            }
            return supported || enabled;
        }
        catch { return false; }
    }
}
