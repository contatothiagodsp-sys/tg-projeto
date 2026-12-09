using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace ThgOptimization.Infrastructure;

/// <summary>Consultas nativas de rede (iphlpapi.dll / dnsapi.dll) sem WMI ou processos externos.</summary>
public static class NetworkUtil
{
    [DllImport("iphlpapi.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetBestInterface(uint dwDestAddr, out uint pdwBestIfIndex);

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool NativeFlushDnsCache();

    /// <summary>Índice IPv4 da interface escolhida pelo roteamento do Windows para alcançar a internet (1.1.1.1).</summary>
    public static int? BestInterfaceIndex()
    {
        try
        {
            uint dest = BitConverter.ToUInt32(IPAddress.Parse("1.1.1.1").GetAddressBytes(), 0);
            if (GetBestInterface(dest, out uint idx) == 0 && idx > 0)
                return unchecked((int)idx);
        }
        catch (Exception ex) { AppLog.Debug("net", ex); }
        return null;
    }

    /// <summary>Adaptador de rede ativo com rota real de internet (prioriza GetBestInterface sobre heurística de gateway).</summary>
    public static NetworkInterface? BestActiveNic(bool preferWiredWhenTied = false)
    {
        NetworkInterface[] all;
        try { all = NetworkInterface.GetAllNetworkInterfaces(); }
        catch { return null; }

        int? bestIdx = BestInterfaceIndex();
        if (bestIdx is int targetIdx)
        {
            foreach (var n in all)
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                try
                {
                    if (n.GetIPProperties().GetIPv4Properties()?.Index == targetIdx)
                        return n;
                }
                catch (Exception swallowed) { Infrastructure.AppLog.Debug("networkutil", swallowed); }
            }
        }

        var candidates = all.Where(n => n.OperationalStatus == OperationalStatus.Up
                                        && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                                        && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)));

        return preferWiredWhenTied
            ? candidates.OrderBy(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 1 : 0).FirstOrDefault()
            : candidates.OrderByDescending(n => n.Speed).FirstOrDefault();
    }

    /// <summary>Limpa o cache local de DNS via dnsapi.dll nativa (sem abrir ipconfig.exe).</summary>
    public static bool FlushDns()
    {
        try { return NativeFlushDnsCache(); }
        catch (Exception ex) { AppLog.Debug("net", ex); return false; }
    }
}
