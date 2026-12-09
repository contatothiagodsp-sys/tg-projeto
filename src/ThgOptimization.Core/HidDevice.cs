using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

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
        HidD_GetHidGuid(out Guid guid);
        IntPtr set = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, 0x02 | 0x10 /* PRESENT | DEVICEINTERFACE */);
        if (set == new IntPtr(-1)) return result;
        try
        {
            string tag = $"vid_{vid:x4}&pid_{pid:x4}";
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int need, IntPtr.Zero);
                if (need <= 0 || need > 4096) continue;
                IntPtr buf = Marshal.AllocHGlobal(need);
                try
                {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6); // cbSize de SP_DEVICE_INTERFACE_DETAIL_DATA_W
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref data, buf, need, out _, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(buf + 4) ?? "";
                    if (path.Contains(tag, StringComparison.OrdinalIgnoreCase)) result.Add(path);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return result;
    }

    /// <summary>Abre (compartilhado) e lê as capacidades: página de uso e tamanho dos relatórios.</summary>
    public static HidDevice? Open(string path)
    {
        var h = CreateFile(path, 0xC0000000 /* READ|WRITE */, 3 /* SHARE_READ|WRITE */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x40000000 /* OVERLAPPED */, IntPtr.Zero);
        if (h.IsInvalid) { h.Dispose(); return null; }
        ushort page = 0; int inLen = 0, outLen = 0;
        try
        {
            if (HidD_GetPreparsedData(h, out IntPtr pre))
            {
                var caps = new byte[64];
                if (HidP_GetCaps(pre, caps) == 0x00110000 /* HIDP_STATUS_SUCCESS */)
                {
                    page = BitConverter.ToUInt16(caps, 2);
                    inLen = BitConverter.ToUInt16(caps, 4);
                    outLen = BitConverter.ToUInt16(caps, 6);
                }
                HidD_FreePreparsedData(pre);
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
            fixed (byte* p = buf)
            {
                bool ok = WriteFile(_handle, p, (uint)buf.Length, out _, &ov);
                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != 997 /* ERROR_IO_PENDING */)
                        throw new IOException($"Falha na escrita HID (Win32 {err}).");
                    if (!_writeEv.WaitOne(timeoutMs))
                    {
                        CancelIoEx(_handle, &ov);
                        GetOverlappedResult(_handle, &ov, out _, true);
                        throw new TimeoutException("O aparelho não aceitou os dados a tempo.");
                    }
                    if (!GetOverlappedResult(_handle, &ov, out _, false))
                        throw new IOException($"Falha ao concluir escrita HID (Win32 {Marshal.GetLastWin32Error()}).");
                }
            }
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
            fixed (byte* p = buf)
            {
                uint read = 0;
                bool ok = ReadFile(_handle, p, (uint)buf.Length, &read, &ov);
                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != 997 /* ERROR_IO_PENDING */) return null;
                    if (!_readEv.WaitOne(timeoutMs))
                    {
                        CancelIoEx(_handle, &ov);
                        GetOverlappedResult(_handle, &ov, out _, true);
                        return null;
                    }
                    if (!GetOverlappedResult(_handle, &ov, out read, false)) return null;
                }
                if (read == 0) return null;
                var copy = new byte[InputLength];
                Buffer.BlockCopy(buf, 0, copy, 0, InputLength);
                return copy;
            }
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

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
    [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, byte[] caps);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid guid, string? enumerator, IntPtr parent, int flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid guid, uint index, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr devInfo);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle hFile, byte* lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, NativeOverlapped* lpOverlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle hFile, byte* lpBuffer, uint nNumberOfBytesToRead, uint* lpNumberOfBytesRead, NativeOverlapped* lpOverlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle hFile, NativeOverlapped* lpOverlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(SafeFileHandle hFile, NativeOverlapped* lpOverlapped, out uint lpNumberOfBytesTransferred, bool bWait);
}
