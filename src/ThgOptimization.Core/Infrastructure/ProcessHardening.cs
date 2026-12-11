using Windows.Win32;
using Windows.Win32.System.LibraryLoader;
using Windows.Win32.System.SystemServices;
using Windows.Win32.System.Threading;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Blindagem do próprio processo (anti-DLL hijacking e mitigação de injeção).
/// </summary>
public static class ProcessHardening
{
    private static int _ran;
    public static bool Applied { get; private set; }

    public static unsafe void Apply()
    {
        if (Interlocked.Exchange(ref _ran, 1) != 0) return;
        try
        {
            if (!OperatingSystem.IsWindows()) return;
            // Remove CWD da busca de DLLs e restringe busca padrão ao diretório do app + System32.
            _ = PInvoke.SetDllDirectory("");
            if (!OperatingSystem.IsWindowsVersionAtLeast(8)) return;
            if (!PInvoke.SetDefaultDllDirectories(LOAD_LIBRARY_FLAGS.LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_FLAGS.LOAD_LIBRARY_SEARCH_SYSTEM32))
                _ = PInvoke.SetDefaultDllDirectories(LOAD_LIBRARY_FLAGS.LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);

            var ext = new PROCESS_MITIGATION_EXTENSION_POINT_DISABLE_POLICY();
            ext.Anonymous.Flags = 1; // bit 0 = DisableExtensionPoints
            _ = PInvoke.SetProcessMitigationPolicy(PROCESS_MITIGATION_POLICY.ProcessExtensionPointDisablePolicy, &ext, (uint)sizeof(PROCESS_MITIGATION_EXTENSION_POINT_DISABLE_POLICY));

            var img = new PROCESS_MITIGATION_IMAGE_LOAD_POLICY();
            img.Anonymous.Flags = 0b111; // NoRemoteImages | NoLowMandatoryLabelImages | PreferSystem32Images
            _ = PInvoke.SetProcessMitigationPolicy(PROCESS_MITIGATION_POLICY.ProcessImageLoadPolicy, &img, (uint)sizeof(PROCESS_MITIGATION_IMAGE_LOAD_POLICY));
            Applied = true;
        }
        catch
        {
            // Em hosts de teste ou versões antigas do Windows, não derruba o carregamento do assembly.
        }
    }
}
