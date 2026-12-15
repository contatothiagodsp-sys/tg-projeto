using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.NetworkManagement.WiFi;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Desativa a varredura periódica de redes Wi-Fi em segundo plano (wlan_intf_opcode_background_scan_enabled = 0) durante
/// partidas, evitando picos de 150–300 ms de latência a cada ~60 s. Restaura as interfaces ao fechar o jogo ou sair do app.
/// Totalmente inofensivo se não houver placa Wi-Fi ou se o serviço WLAN estiver desligado.
/// </summary>
public sealed unsafe class WlanBoost : IDisposable
{
    private readonly List<Guid> _disabled = new();
    private readonly Lock _gate = new();
    private WlanCloseHandleSafeHandle? _clientHandle;

    public int DisableBackgroundScan()
    {
        lock (_gate)
        {
            RestoreUnlocked();
            WLAN_INTERFACE_INFO_LIST* listPtr = null;
            try
            {
                if (PInvoke.WlanOpenHandle(2, out _, out var handle) != 0 || handle.IsInvalid)
                {
                    handle.Dispose();
                    return 0;
                }
                _clientHandle = handle;
                if (PInvoke.WlanEnumInterfaces(_clientHandle, out listPtr) != 0 || listPtr == null)
                {
                    CloseClientHandleUnlocked();
                    return 0;
                }

                int count = (int)listPtr->dwNumberOfItems;
                for (int i = 0; i < count; i++)
                {
                    var info = listPtr->InterfaceInfo[i];
                    if (info.isState != WLAN_INTERFACE_STATE.wlan_interface_state_connected) continue;
                    var guid = info.InterfaceGuid;

                    if (PInvoke.WlanQueryInterface(_clientHandle, in guid, (WLAN_INTF_OPCODE)WlanIntfOpcodeBackgroundScanEnabled, out uint size, out void* data, out _) == 0
                        && data != null)
                    {
                        bool wasEnabled = size >= 4 && *(int*)data != 0;
                        PInvoke.WlanFreeMemory(data);
                        if (!wasEnabled) continue;
                    }
                    else
                    {
                        continue;
                    }

                    int off = 0;
                    if (PInvoke.WlanSetInterface(_clientHandle, in guid, (WLAN_INTF_OPCODE)WlanIntfOpcodeBackgroundScanEnabled, new ReadOnlySpan<byte>(&off, sizeof(int))) == 0)
                        _disabled.Add(guid);
                }
                // Mantém o handle aberto durante a sessão: o serviço WLAN restaura a varredura se o cliente fechar o handle.
                if (_disabled.Count == 0) CloseClientHandleUnlocked();
                return _disabled.Count;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                CloseClientHandleUnlocked();
                return 0;
            }
            catch (Exception ex)
            {
                AppLog.Debug("rede", ex);
                return _disabled.Count;
            }
            finally
            {
                if (listPtr != null) try { PInvoke.WlanFreeMemory(listPtr); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
            }
        }
    }

    public void RestoreBackgroundScan()
    {
        lock (_gate) RestoreUnlocked();
    }

    public void Dispose() => RestoreBackgroundScan();

    private void CloseClientHandleUnlocked()
    {
        if (_clientHandle == null) return;
        try { _clientHandle.Dispose(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
        _clientHandle = null;
    }

    private void RestoreUnlocked()
    {
        if (_disabled.Count == 0 && _clientHandle == null) return;
        WlanCloseHandleSafeHandle? tempHandle = null;
        var handle = _clientHandle;
        try
        {
            if ((handle == null || handle.IsInvalid) && _disabled.Count > 0)
            {
                if (PInvoke.WlanOpenHandle(2, out _, out var opened) == 0 && !opened.IsInvalid)
                    handle = tempHandle = opened;
                else
                    opened.Dispose();
            }
            if (handle != null && !handle.IsInvalid)
            {
                int on = 1;
                foreach (var g in _disabled)
                {
                    var guid = g;
                    try { PInvoke.WlanSetInterface(handle, in guid, (WLAN_INTF_OPCODE)WlanIntfOpcodeBackgroundScanEnabled, new ReadOnlySpan<byte>(&on, sizeof(int))); }
                    catch (Exception swallowed) { Infrastructure.AppLog.Debug("wlanboost", swallowed); }
                }
            }
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("wlanboost", swallowed); }
        finally
        {
            _disabled.Clear();
            CloseClientHandleUnlocked();
            if (tempHandle != null) try { tempHandle.Dispose(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
        }
    }

    // wlan_intf_opcode_background_scan_enabled = 2 (wlan_intf_opcode_autoconf_start(0)+2 em wlanapi.h)
    internal const uint WlanIntfOpcodeBackgroundScanEnabled = 2;
}
