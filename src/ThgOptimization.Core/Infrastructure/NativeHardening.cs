using System.Runtime.InteropServices;

// Garante que todos os P/Invokes do assembly busquem apenas System32 por padrão (anti DLL-hijacking),
// exceto classes que explicitamente anotarem outro conjunto (ex.: nvml.dll em SafeDirectories).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
