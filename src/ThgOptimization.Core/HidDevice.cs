using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.Devices.HumanInterfaceDevice;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

namespace ThgOptimization;

/// <summary>
/// Dispositivo HID aberto pelo caminho do Windows (SetupAPI + CreateFile), com escrita e leitura com tempo limite:
/// nenhuma operação espera mais que o timeout (padrão 2 s), então um aparelho que não responde nunca trava o app.
/// </summary>
public sealed unsafe class HidDevice : IDisposable
{
    public string Path { get; }
    public ushort UsagePage { get; }
    public int InputLength { get; }
    public int OutputLength { get; }
    private readonly SafeFileHandle _handle;
    private readonly ManualResetEvent _writeEv = new(false);
    private readonly ManualResetEvent _readEv = new(false);

    private HidDevice(string path, SafeFileHandle handle, ushort usagePage, int inLen, int outLen)
    { Path = path; _handle = handle; UsagePage = usagePage; InputLength = inLen; OutputLength = outLen; }

    /// <summary>Caminhos das interfaces HID presentes com este VID/PID.</summary>
    public static List<string> Find(ushort vid, ushort pid)
    {
        var result = new List<string>();
        PInvoke.HidD_GetHidGuid(out Guid guid);
        HDEVINFO set = PInvoke.SetupDiGetClassDevs(&guid, null, HWND.Null, SETUP_DI_GET_CLASS_DEVS_FLAGS.DIGCF_PRESENT | SETUP_DI_GET_CLASS_DEVS_FLAGS.DIGCF_DEVICEINTERFACE);
        if (set.IsNull || set.Value == new IntPtr(-1)) return result;
        try
        {
            string tag = $"vid_{vid:x4}&pid_{pid:x4}";
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set.Value, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set.Value, ref data, IntPtr.Zero, 0, out int need, IntPtr.Zero);
                if (need <= 0 || need > 4096) continue;
                IntPtr buf = Marshal.AllocHGlobal(need);
                try
                {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6); // cbSize de SP_DEVICE_INTERFACE_DETAIL_DATA_W
                    if (!SetupDiGetDeviceInterfaceDetail(set.Value, ref data, buf, need, out _, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(buf + 4) ?? "";
                    if (path.Contains(tag, StringComparison.OrdinalIgnoreCase)) result.Add(path);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { PInvoke.SetupDiDestroyDeviceInfoList(set); }
        return result;
    }

    /// <summary>Abre (compartilhado) e lê as capacidades: página de uso e tamanho dos relatórios.</summary>
    public static HidDevice? Open(string path)
    {
        var h = PInvoke.CreateFile(path, 0xC0000000 /* READ|WRITE */, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE,
            null, FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OVERLAPPED, null);
        if (h.IsInvalid) { h.Dispose(); return null; }
        ushort page = 0; int inLen = 0, outLen = 0;
        try
        {
            if (PInvoke.HidD_GetPreparsedData(h, out var pre))
            {
                using (pre)
                {
                    bool preRef = false;
                    pre.DangerousAddRef(ref preRef);
                    try
                    {
                        if (PInvoke.HidP_GetCaps((PHIDP_PREPARSED_DATA)pre.DangerousGetHandle(), out var caps) == 0x00110000 /* HIDP_STATUS_SUCCESS */)
                        {
                            page = caps.UsagePage;
                            inLen = caps.InputReportByteLength;
                            outLen = caps.OutputReportByteLength;
                        }
                    }
                    finally { if (preRef) pre.DangerousRelease(); }
                }
            }
            if (outLen == 0) { h.Dispose(); return null; }
            return new HidDevice(path, h, page, inLen, outLen);
        }
        catch { h.Dispose(); throw; }
    }

    /// <summary>Escreve um relatório (o 1º byte é o ID do relatório), completado com zeros até o tamanho do aparelho, sem alocar CTS/Tasks.</summary>
    public void Write(ReadOnlySpan<byte> report, int timeoutMs = 2000)
    {
        lock (_wlock)
        {
            var buf = _wbuf ??= new byte[OutputLength];
            int n = Math.Min(report.Length, OutputLength);
            report[..n].CopyTo(buf);
            buf.AsSpan(n).Clear();
            _writeEv.Reset();
            var ov = new NativeOverlapped { EventHandle = _writeEv.SafeWaitHandle.DangerousGetHandle() };
            bool addRef = false;
            _handle.DangerousAddRef(ref addRef);
            try
            {
                var h = new HANDLE(_handle.DangerousGetHandle());
                fixed (byte* p = buf)
                {
                    uint written = 0;
                    bool ok = PInvoke.WriteFile(h, p, (uint)buf.Length, &written, &ov);
                    if (!ok)
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err != 997 /* ERROR_IO_PENDING */)
                            throw new IOException($"Falha na escrita HID (Win32 {err}).");
                        if (!_writeEv.WaitOne(timeoutMs))
                        {
                            PInvoke.CancelIoEx(h, &ov);
                            PInvoke.GetOverlappedResult(h, &ov, &written, true);
                            throw new TimeoutException("O aparelho não aceitou os dados a tempo.");
                        }
                        if (!PInvoke.GetOverlappedResult(h, &ov, &written, false))
                            throw new IOException($"Falha ao concluir escrita HID (Win32 {Marshal.GetLastWin32Error()}).");
                    }
                }
            }
            finally { if (addRef) _handle.DangerousRelease(); }
        }
    }
    private readonly object _wlock = new(), _rlock = new();
    private byte[]? _wbuf, _rbuf;

    /// <summary>Lê um relatório. Devolve null se nada chegou dentro do tempo.</summary>
    public byte[]? Read(int timeoutMs)
    {
        if (InputLength <= 0) return null;
        lock (_rlock)
        {
            var buf = _rbuf ??= new byte[InputLength];
            _readEv.Reset();
            var ov = new NativeOverlapped { EventHandle = _readEv.SafeWaitHandle.DangerousGetHandle() };
            bool addRef = false;
            _handle.DangerousAddRef(ref addRef);
            try
            {
                var h = new HANDLE(_handle.DangerousGetHandle());
                fixed (byte* p = buf)
                {
                    uint read = 0;
                    bool ok = PInvoke.ReadFile(h, p, (uint)buf.Length, &read, &ov);
                    if (!ok)
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err != 997 /* ERROR_IO_PENDING */) return null;
                        if (!_readEv.WaitOne(timeoutMs))
                        {
                            PInvoke.CancelIoEx(h, &ov);
                            PInvoke.GetOverlappedResult(h, &ov, &read, true);
                            return null;
                        }
                        if (!PInvoke.GetOverlappedResult(h, &ov, &read, false)) return null;
                    }
                    if (read == 0) return null;
                    var copy = new byte[InputLength];
                    Buffer.BlockCopy(buf, 0, copy, 0, InputLength);
                    return copy;
                }
            }
            finally { if (addRef) _handle.DangerousRelease(); }
        }
    }

    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _handle.Dispose(); } catch (Exception ex) { Infrastructure.AppLog.Debug("hid", ex); }
        try { _writeEv.Dispose(); } catch (Exception ex) { Infrastructure.AppLog.Debug("hid", ex); }
        try { _readEv.Dispose(); } catch (Exception ex) { Infrastructure.AppLog.Debug("hid", ex); }
    }

    // SP_DEVICE_INTERFACE_DATA / DETAIL_DATA_W têm empacotamento diferente entre x86 e x64 (PInvoke005 em AnyCPU): ficam à mão.
    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid guid, uint index, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr devInfo);
}
