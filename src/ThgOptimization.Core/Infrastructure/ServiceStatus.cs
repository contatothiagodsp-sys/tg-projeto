using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Services;

namespace ThgOptimization.Infrastructure;

/// <summary>Controle e consulta de serviços do Windows direto pelo SCM (advapi32.dll), evitando abrir sc.exe em caminhos quentes.</summary>
public static class ServiceStatus
{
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
    public static unsafe bool StopService(string name, int timeoutMs = 20_000)
    {
        try
        {
            using var scm = PInvoke.OpenSCManager((string?)null, (string?)null, ScManagerConnect);
            if (scm.IsInvalid) return false;
            using var svc = PInvoke.OpenService(scm, name, ServiceStop | ServiceQueryStatus);
            if (svc.IsInvalid) return Marshal.GetLastWin32Error() == ErrorServiceDoesNotExist;
            if (PInvoke.QueryServiceStatus(svc, out var cur) && (uint)cur.dwCurrentState == ServiceStopped) return true;
            if (!PInvoke.ControlService(svc, ServiceControlStop, out _))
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
    public static unsafe bool StartService(string name, int timeoutMs = 20_000)
    {
        try
        {
            using var scm = PInvoke.OpenSCManager((string?)null, (string?)null, ScManagerConnect);
            if (scm.IsInvalid) return false;
            using var svc = PInvoke.OpenService(scm, name, ServiceStart | ServiceQueryStatus);
            if (svc.IsInvalid) return false;
            if (PInvoke.QueryServiceStatus(svc, out var cur) && (uint)cur.dwCurrentState == ServiceRunning) return true;
            if (!PInvoke.StartService(svc, default))
            {
                int err = Marshal.GetLastWin32Error();
                if (err == ErrorServiceAlreadyRunning) return true;
                return false;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < timeoutMs)
            {
                if (PInvoke.QueryServiceStatus(svc, out var st) && (uint)st.dwCurrentState == ServiceRunning) return true;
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
            using var scm = PInvoke.OpenSCManager((string?)null, (string?)null, ScManagerConnect);
            if (scm.IsInvalid) return false;
            using var svc = PInvoke.OpenService(scm, name, ServiceChangeConfig);
            if (svc.IsInvalid) return false;
            bool addRef = false;
            svc.DangerousAddRef(ref addRef);
            try
            {
                if (!PInvoke.ChangeServiceConfig((SC_HANDLE)svc.DangerousGetHandle(), (ENUM_SERVICE_TYPE)ServiceNoChange, (SERVICE_START_TYPE)startType, (SERVICE_ERROR)ServiceNoChange,
                    null, null, null, null, null, null, null))
                    return false;
            }
            finally { if (addRef) svc.DangerousRelease(); }
            if (delayedAutoStart is bool delayed && startType == 2)
            {
                var info = new SERVICE_DELAYED_AUTO_START_INFO { fDelayedAutostart = delayed };
                PInvoke.ChangeServiceConfig2W(svc, SERVICE_CONFIG.SERVICE_CONFIG_DELAYED_AUTO_START_INFO, &info);
            }
            return true;
        }
        catch { return false; }
    }

    private static uint? State(string name, out int win32Err)
    {
        win32Err = 0;
        using var scm = PInvoke.OpenSCManager((string?)null, (string?)null, ScManagerConnect);
        if (scm.IsInvalid) { win32Err = Marshal.GetLastWin32Error(); return null; }
        using var svc = PInvoke.OpenService(scm, name, ServiceQueryStatus);
        if (svc.IsInvalid) { win32Err = Marshal.GetLastWin32Error(); return null; }
        return PInvoke.QueryServiceStatus(svc, out var st) ? (uint)st.dwCurrentState : null;
    }

    private const uint ScManagerConnect = 0x0001, ServiceQueryStatus = 0x0004, ServiceChangeConfig = 0x0002,
        ServiceStart = 0x0010, ServiceStop = 0x0020, ServiceControlStop = 0x00000001,
        ServiceStopped = 1, ServiceRunning = 4, ServiceNoChange = 0xFFFFFFFF;
    private const int ErrorServiceDoesNotExist = 1060, ErrorServiceAlreadyRunning = 1056, ErrorServiceNotActive = 1062, ErrorServiceCannotAcceptCtrl = 1061;
}
