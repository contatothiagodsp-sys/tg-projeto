using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Blindagem do próprio processo elevado (anti-DLL hijacking e mitigação de injeção).
/// Roda automaticamente na carga do módulo antes de o WPF carregar bibliotecas extras.
/// </summary>
internal static class ProcessHardening
{
    private const uint LoadLibrarySearchApplicationDir = 0x00000200;
    private const uint LoadLibrarySearchSystem32 = 0x00000800;
    private const uint LoadLibrarySearchDefaultDirs = 0x00001000;

    private const int ProcessExtensionPointDisablePolicy = 6;
    private const int ProcessImageLoadPolicy = 10;

    [StructLayout(LayoutKind.Sequential)]
    private struct MitigationExtensionPointDisable
    {
        public uint Flags; // bit 0 = DisableExtensionPoints
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MitigationImageLoad
    {
        public uint Flags; // bit 0 = NoRemoteImages, bit 1 = NoLowMandatoryLabelImages, bit 2 = PreferSystem32Images
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetDefaultDllDirectories(uint directoryFlags);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetDllDirectoryW(string lpPathName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessMitigationPolicy(int mitigationPolicy, ref MitigationExtensionPointDisable lpBuffer, IntPtr dwLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessMitigationPolicy(int mitigationPolicy, ref MitigationImageLoad lpBuffer, IntPtr dwLength);

    public static bool Applied { get; private set; }

    [ModuleInitializer]
    internal static void Apply()
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return;
            // Remove CWD da busca de DLLs e restringe busca padrão ao diretório do app + System32.
            _ = SetDllDirectoryW("");
            if (!SetDefaultDllDirectories(LoadLibrarySearchApplicationDir | LoadLibrarySearchSystem32))
                _ = SetDefaultDllDirectories(LoadLibrarySearchDefaultDirs);

            var ext = new MitigationExtensionPointDisable { Flags = 1 };
            _ = SetProcessMitigationPolicy(ProcessExtensionPointDisablePolicy, ref ext, (IntPtr)Marshal.SizeOf<MitigationExtensionPointDisable>());

            var img = new MitigationImageLoad { Flags = 0b111 }; // NoRemoteImages | NoLowMandatoryLabelImages | PreferSystem32Images
            _ = SetProcessMitigationPolicy(ProcessImageLoadPolicy, ref img, (IntPtr)Marshal.SizeOf<MitigationImageLoad>());
            Applied = true;
        }
        catch
        {
            // Em hosts de teste ou versões antigas do Windows, não derruba o carregamento do assembly.
        }
    }
}
