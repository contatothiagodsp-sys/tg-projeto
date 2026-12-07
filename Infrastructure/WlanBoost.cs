using System.Runtime.InteropServices;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Desativa a varredura periódica de redes Wi-Fi em segundo plano (wlan_intf_opcode_background_scan_enabled = 0) durante
/// partidas, evitando picos de 150–300 ms de latência a cada ~60 s. Restaura as interfaces ao fechar o jogo ou sair do app.
/// Totalmente inofensivo se não houver placa Wi-Fi ou se o serviço WLAN estiver desligado.
/// </summary>
public sealed class WlanBoost
{
    private readonly List<Guid> _disabled = new();
    private readonly object _gate = new();

    public int DisableBackgroundScan()
    {
        lock (_gate)
        {
            RestoreUnlocked();
            IntPtr client = IntPtr.Zero;
            IntPtr listPtr = IntPtr.Zero;
            try
            {
                if (WlanOpenHandle(2, IntPtr.Zero, out _, out client) != 0 || client == IntPtr.Zero) return 0;
                if (WlanEnumInterfaces(client, IntPtr.Zero, out listPtr) != 0 || listPtr == IntPtr.Zero) return 0;

                int count = Marshal.ReadInt32(listPtr, 0);
                // WLAN_INTERFACE_INFO_LIST: dwNumberOfItems@0 (4), dwIndex@4 (4), InterfaceInfo[0]@8
                // WLAN_INTERFACE_INFO: InterfaceGuid@0 (16), strInterfaceDescription@16 (512), isState@528 (4) => 532 bytes
                const int headerSize = 8, itemSize = 532;
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = listPtr + headerSize + i * itemSize;
                    var guid = Marshal.PtrToStructure<Guid>(item);
                    int state = Marshal.ReadInt32(item, 528);
                    if (state != 1 /* wlan_interface_state_connected */) continue;

                    if (WlanQueryInterface(client, ref guid, WlanIntfOpcodeBackgroundScanEnabled, IntPtr.Zero, out uint size, out IntPtr data, out _) == 0
                        && data != IntPtr.Zero)
                    {
                        bool wasEnabled = size >= 4 && Marshal.ReadInt32(data) != 0;
                        WlanFreeMemory(data);
                        if (!wasEnabled) continue;
                    }
                    else
                    {
                        continue;
                    }

                    int off = 0;
                    if (WlanSetInterface(client, ref guid, WlanIntfOpcodeBackgroundScanEnabled, 4, ref off, IntPtr.Zero) == 0)
                        _disabled.Add(guid);
                }
                return _disabled.Count;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return 0;
            }
            catch (Exception ex)
            {
                AppLog.Debug("rede", ex);
                return _disabled.Count;
            }
            finally
            {
                if (listPtr != IntPtr.Zero) try { WlanFreeMemory(listPtr); } catch { }
                if (client != IntPtr.Zero) try { WlanCloseHandle(client, IntPtr.Zero); } catch { }
            }
        }
    }

    public void RestoreBackgroundScan()
    {
        lock (_gate) RestoreUnlocked();
    }

    private void RestoreUnlocked()
    {
        if (_disabled.Count == 0) return;
        IntPtr client = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out client) != 0 || client == IntPtr.Zero) return;
            int on = 1;
            foreach (var g in _disabled)
            {
                var guid = g;
                try { WlanSetInterface(client, ref guid, WlanIntfOpcodeBackgroundScanEnabled, 4, ref on, IntPtr.Zero); }
                catch { }
            }
        }
        catch { }
        finally
        {
            _disabled.Clear();
            if (client != IntPtr.Zero) try { WlanCloseHandle(client, IntPtr.Zero); } catch { }
        }
    }

    private const uint WlanIntfOpcodeBackgroundScanEnabled = 13;

    [DllImport("wlanapi.dll")]
    private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanQueryInterface(IntPtr hClientHandle, ref Guid pInterfaceGuid, uint opCode, IntPtr pReserved, out uint pdwDataSize, out IntPtr ppData, out uint pWlanOpcodeValueType);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanSetInterface(IntPtr hClientHandle, ref Guid pInterfaceGuid, uint opCode, uint dwDataSize, ref int pData, IntPtr pReserved);
    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr pMemory);
}
