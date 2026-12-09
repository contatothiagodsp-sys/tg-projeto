using System.Runtime.InteropServices;

namespace ThgOptimization.Infrastructure;

/// <summary>Controle e consulta de serviços do Windows direto pelo SCM (advapi32.dll), evitando abrir sc.exe em caminhos quentes.</summary>
public static class ServiceStatus
{
    private sealed class SafeServiceHandle : SafeHandle
    {
        public SafeServiceHandle() : base(IntPtr.Zero, ownsHandle: true) { }
        public override bool IsInvalid => handle == IntPtr.Zero;
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    /// <summary>true = rodando, false = parado/em transição, null = serviço inexistente ou sem acesso.</summary>
    public static bool? IsRunning(string name) => State(name, out _) is uint st ? st == ServiceRunning : null;

    /// <summary>Espera o serviço terminar de parar. true = parado ou inexistente; false = acesso negado ou timeout.</summary>
    public static bool WaitStopped(string name, TimeSpan timeout)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var st = State(name, out int win32Err);
            if (st == ServiceStopped || win32Err == ErrorServiceDoesNotExist) return true;
            if (st == null) return false;
            if (clock.Elapsed >= timeout) return false;
            Thread.Sleep(150);
        }
    }

    /// <summary>Para um serviço via ControlService(STOP) + WaitStopped nativos. false = não parou ou sem permissão.</summary>
    public static bool StopService(string name, int timeoutMs = 20_000)
    {
        try
        {
            using var scm = OpenSCManager(null, null, ScManagerConnect);
            if (scm.IsInvalid) return false;
            using var svc = OpenService(scm, name, ServiceStop | ServiceQueryStatus);
            if (svc.IsInvalid) return Marshal.GetLastWin32Error() == ErrorServiceDoesNotExist;
            if (QueryServiceStatus(svc, out var cur) && cur.CurrentState == ServiceStopped) return true;
            if (!ControlService(svc, ServiceControlStop, out _))
            {
                int err = Marshal.GetLastWin32Error();
                if (err == ErrorServiceNotActive) return true;
                if (err != ErrorServiceCannotAcceptCtrl) return false;
            }
            return WaitStopped(name, TimeSpan.FromMilliseconds(timeoutMs));
        }
        catch { return false; }
    }

    /// <summary>Inicia um serviço via StartServiceW nativo.</summary>
    public static bool StartService(string name, int timeoutMs = 20_000)
    {
        try
        {
            using var scm = OpenSCManager(null, null, ScManagerConnect);
            if (scm.IsInvalid) return false;
            using var svc = OpenService(scm, name, ServiceStart | ServiceQueryStatus);
            if (svc.IsInvalid) return false;
            if (QueryServiceStatus(svc, out var cur) && cur.CurrentState == ServiceRunning) return true;
            if (!StartServiceW(svc, 0, IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                if (err == ErrorServiceAlreadyRunning) return true;
                return false;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < timeoutMs)
            {
                if (QueryServiceStatus(svc, out var st) && st.CurrentState == ServiceRunning) return true;
                Thread.Sleep(150);
            }
            return false;
        }
        catch { return false; }
    }

    /// <summary>Altera o tipo de inicialização (2=Auto, 3=Manual, 4=Disabled) e opcionalmente DelayedAutoStart.</summary>
    public static unsafe bool SetStartType(string name, uint startType, bool? delayedAutoStart = null)
    {
        try
        {
            using var scm = OpenSCManager(null, null, ScManagerConnect);
            if (scm.IsInvalid) return false;
            using var svc = OpenService(scm, name, ServiceChangeConfig);
            if (svc.IsInvalid) return false;
            if (!ChangeServiceConfigW(svc, ServiceNoChange, startType, ServiceNoChange, null, null, IntPtr.Zero, null, null, null, null))
                return false;
            if (delayedAutoStart is bool delayed && startType == 2)
            {
                int flag = delayed ? 1 : 0;
                ChangeServiceConfig2W(svc, ServiceConfigDelayedAutoStartInfo, &flag);
            }
            return true;
        }
        catch { return false; }
    }

    private static uint? State(string name, out int win32Err)
    {
        win32Err = 0;
        using var scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm.IsInvalid) { win32Err = Marshal.GetLastWin32Error(); return null; }
        using var svc = OpenService(scm, name, ServiceQueryStatus);
        if (svc.IsInvalid) { win32Err = Marshal.GetLastWin32Error(); return null; }
        return QueryServiceStatus(svc, out var st) ? st.CurrentState : null;
    }

    private const uint ScManagerConnect = 0x0001, ServiceQueryStatus = 0x0004, ServiceChangeConfig = 0x0002,
        ServiceStart = 0x0010, ServiceStop = 0x0020, ServiceControlStop = 0x00000001,
        ServiceStopped = 1, ServiceRunning = 4, ServiceNoChange = 0xFFFFFFFF, ServiceConfigDelayedAutoStartInfo = 3;
    private const int ErrorServiceDoesNotExist = 1060, ErrorServiceAlreadyRunning = 1056, ErrorServiceNotActive = 1062, ErrorServiceCannotAcceptCtrl = 1061;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeServiceHandle OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeServiceHandle OpenService(SafeServiceHandle scm, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool QueryServiceStatus(SafeServiceHandle service, out SERVICE_STATUS status);
    [DllImport("advapi32.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool ControlService(SafeServiceHandle service, uint control, out SERVICE_STATUS status);
    [DllImport("advapi32.dll", EntryPoint = "StartServiceW", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool StartServiceW(SafeServiceHandle service, uint numServiceArgs, IntPtr serviceArgVectors);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool ChangeServiceConfigW(SafeServiceHandle service, uint serviceType, uint startType, uint errorControl, string? binaryPath, string? loadOrderGroup, IntPtr tagId, string? deps, string? startName, string? password, string? displayName);
    [DllImport("advapi32.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern unsafe bool ChangeServiceConfig2W(SafeServiceHandle service, uint infoLevel, int* info);
    [DllImport("advapi32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
