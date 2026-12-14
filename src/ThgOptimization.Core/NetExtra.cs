using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ThgOptimization;

public sealed record ServerPing(string Name, string Note, double? Ms, double? Jitter)
{
    public string Value => Ms is double m ? $"{m:0} ms · variação {Jitter:0.#} ms" : "sem resposta";
    public string Level => Ms is not double m ? "—" : m < 35 ? "ÓTIMO" : m < 70 ? "BOM" : m < 120 ? "MÉDIO" : "ALTO";
}

public sealed record DnsResult(string Name, string Server, double? Ms, bool Current)
{
    public string Value => Ms is double m ? $"{m:0} ms" + (Current ? " · em uso" : "") : "sem resposta";
}

/// <summary>
/// Rede para jogos: tempo até datacenters onde ficam servidores de jogos (conexão TCP, que passa por firewalls que
/// bloqueiam ping) e comparação de servidores DNS (consulta DNS real por UDP, medida em ms), com troca reversível.
/// </summary>
public static class NetExtra
{
    private static readonly (string Name, string Host, string Note)[] Servers =
    {
        ("AWS São Paulo", "ec2.sa-east-1.amazonaws.com", "Amazon no Brasil: onde ficam servidores de muitos jogos online"),
        ("Google Cloud (mais próximo)", "www.google.com", "Rede do Google: mostra a qualidade da rota do seu provedor"),
        ("Cloudflare (mais próximo)", "1.1.1.1", "Rede da Cloudflare: referência de latência do provedor"),
        ("AWS Virgínia, EUA", "ec2.us-east-1.amazonaws.com", "Servidores norte-americanos (jogos sem servidor no Brasil)"),
        ("AWS Frankfurt, Europa", "ec2.eu-central-1.amazonaws.com", "Servidores europeus"),
    };

    public static async Task<List<ServerPing>> PingServersAsync(CancellationToken ct)
    {
        var tasks = Servers.Select(async s =>
        {
            var times = new List<double>();
            for (int i = 0; i < 5 && !ct.IsCancellationRequested; i++)
            {
                if (await TcpConnectMs(s.Host, 443, ct) is double ms) times.Add(ms);
                await Task.Delay(150, ct);
            }
            if (times.Count == 0) return new ServerPing(s.Name, s.Note, null, null);
            double jitter = ComputeJitter(times);
            times.Sort();
            double med = times[times.Count / 2];
            return new ServerPing(s.Name, s.Note, med, jitter);
        });
        return (await Task.WhenAll(tasks)).ToList();
    }

    internal static double ComputeJitter(IReadOnlyList<double> times)
    {
        if (times.Count <= 1) return 0;
        double sum = 0;
        for (int i = 1; i < times.Count; i++) sum += Math.Abs(times[i] - times[i - 1]);
        return sum / (times.Count - 1);
    }

    /// <summary>Tempo do aperto de mão TCP (ida e volta), sem enviar dados (IPv4 com fallback IPv6).</summary>
    private static async Task<double?> TcpConnectMs(string host, int port, CancellationToken ct)
    {
        try
        {
            var addrs = await Dns.GetHostAddressesAsync(host, ct);
            var ip = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                     ?? addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetworkV6);
            if (ip == null) return null;
            using var c = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(2000);
            var sw = Stopwatch.StartNew();
            await c.ConnectAsync(ip, port, timeout.Token);
            return sw.Elapsed.TotalMilliseconds;
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ DNS

    public static readonly (string Name, string Primary, string Secondary)[] PublicDns =
    {
        ("Cloudflare", "1.1.1.1", "1.0.0.1"),
        ("Google", "8.8.8.8", "8.8.4.4"),
        ("Quad9", "9.9.9.9", "149.112.112.112"),
        ("OpenDNS", "208.67.222.222", "208.67.220.220"),
        ("Cloudflare IPv6", "2606:4700:4700::1111", "2606:4700:4700::1001"),
        ("Google IPv6", "2001:4860:4860::8888", "2001:4860:4860::8844"),
    };

    private static readonly string[] TestDomains =
        { "steampowered.com", "riotgames.com", "epicgames.com", "discord.com", "youtube.com", "twitch.tv", "ea.com", "battle.net" };

    /// <summary>Mede cada DNS com consultas reais (mediana de 2 rodadas em 8 domínios de jogos e serviços).</summary>
    public static async Task<List<DnsResult>> BenchmarkDnsAsync(CancellationToken ct)
    {
        var current = CurrentDns();
        var servers = PublicDns.Select(d => (d.Name, d.Primary)).ToList();
        foreach (var c in current.Where(c => servers.All(s => s.Primary != c)))
            servers.Insert(0, (IPAddress.TryParse(c, out var ip) && IsPrivate(ip) ? "Roteador / provedor" : "Provedor", c));

        var results = new List<DnsResult>();
        foreach (var (name, server) in servers)
        {
            var times = new List<double>();
            for (int round = 0; round < 2; round++)
                foreach (var d in TestDomains)
                    if (await QueryMs(server, d, ct) is double ms) times.Add(ms);
            times.Sort();
            results.Add(new DnsResult(name, server, times.Count >= 4 ? times[times.Count / 2] : null, current.Contains(server)));
        }
        return results.OrderBy(r => r.Ms ?? double.MaxValue).ToList();
    }

    private static bool IsPrivate(IPAddress ip)
    {
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC;
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168);
    }

    /// <summary>Consulta DNS do tipo A/AAAA por UDP (IPv4 ou IPv6), e devolve o tempo de resposta.</summary>
    private static async Task<double?> QueryMs(string server, string domain, CancellationToken ct)
    {
        try
        {
            if (!IPAddress.TryParse(server, out var ip)) return null;
            var q = new List<byte> { (byte)Random.Shared.Next(256), (byte)Random.Shared.Next(256), 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (var label in domain.Split('.')) { q.Add((byte)label.Length); q.AddRange(System.Text.Encoding.ASCII.GetBytes(label)); }
            q.AddRange(new byte[] { 0, 0, 1, 0, 1 });
            using var udp = new UdpClient(ip.AddressFamily);
            udp.Connect(ip, 53);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(1500);
            var sw = Stopwatch.StartNew();
            await udp.SendAsync(q.ToArray(), timeout.Token);
            var resp = await udp.ReceiveAsync(timeout.Token);
            double ms = sw.Elapsed.TotalMilliseconds;
            return resp.Buffer.Length >= 12 && resp.Buffer[0] == q[0] && resp.Buffer[1] == q[1] ? ms : null;
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ trocar o DNS do adaptador

    private static NetworkInterface? ActiveNic() => Infrastructure.NetworkUtil.BestActiveNic(preferWiredWhenTied: true);

    public static List<string> CurrentDns() =>
        ActiveNic()?.GetIPProperties().DnsAddresses
            .Where(a => a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
            .Where(a => !IPAddress.IsLoopback(a) && !a.ToString().StartsWith("fec0:", StringComparison.OrdinalIgnoreCase))
            .Select(a => a.ToString())
            .Distinct()
            .ToList()
        ?? new List<string>();

    /// <summary>Usa o DNS escolhido no adaptador ativo. Guarda como estava (automático ou os endereços fixos) para voltar.</summary>
    public static string SetDns(string primary, string secondary, AppSettings st)
    {
        var nic = ActiveNic();
        if (nic == null) return "Nenhuma conexão ativa encontrada.";
        if (!IPAddress.TryParse(primary, out var pIp) || !IPAddress.TryParse(secondary, out var sIp) || !IsSafeNicName(nic.Name)) return "Endereço inválido.";
        string pStr = pIp.ToString(), sStr = sIp.ToString();
        if (!st.TweakBackup.ContainsKey("net.dns"))
        {
            bool dhcpDns = IsDnsAutomatic(nic);
            var v4Dns = nic.GetIPProperties().DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList();
            st.TweakBackup["net.dns"] = $"{nic.Name}|" + (dhcpDns ? "dhcp" : string.Join(",", v4Dns));
        }
        string family = pIp.AddressFamily == AddressFamily.InterNetworkV6 ? "ipv6" : "ipv4";
        string netsh = Infrastructure.ProcessRunner.SystemTool("netsh.exe");
        var (c1, o1) = SecurityAudit.Run(netsh, $"interface {family} set dnsservers name=\"{nic.Name}\" source=static address={pStr} register=primary validate=no", 20_000);
        if (c1 != 0) return o1.Trim();
        SecurityAudit.Run(netsh, $"interface {family} add dnsservers name=\"{nic.Name}\" address={sStr} index=2 validate=no", 20_000);
        if (!Infrastructure.NetworkUtil.FlushDns())
            SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("ipconfig.exe"), "/flushdns", 10_000);
        st.Save();
        return "";
    }

    internal interface IDnsStore
    {
        string? SetDhcp(string nicName);
        string? SetStatic(string nicName, IReadOnlyList<string> addresses);
        void Flush();
        (bool Found, bool Automatic, IReadOnlyList<string> Addresses) ReadDns(string nicName);
    }

    private sealed class RegistryDnsStore : IDnsStore
    {
        public static readonly RegistryDnsStore Instance = new();

        public string? SetDhcp(string nicName)
        {
            string netsh = Infrastructure.ProcessRunner.SystemTool("netsh.exe");
            var (c, o) = SecurityAudit.Run(netsh, $"interface ipv4 set dnsservers name=\"{nicName}\" source=dhcp", 20_000);
            return c == 0 ? null : (string.IsNullOrWhiteSpace(o) ? $"netsh falhou (código {c})." : o.Trim());
        }

        public string? SetStatic(string nicName, IReadOnlyList<string> addresses)
        {
            string netsh = Infrastructure.ProcessRunner.SystemTool("netsh.exe");
            for (int i = 0; i < addresses.Count; i++)
            {
                var (c, o) = SecurityAudit.Run(netsh, i == 0
                    ? $"interface ipv4 set dnsservers name=\"{nicName}\" source=static address={addresses[0]} register=primary validate=no"
                    : $"interface ipv4 add dnsservers name=\"{nicName}\" address={addresses[i]} index={i + 1} validate=no", 20_000);
                if (c != 0) return string.IsNullOrWhiteSpace(o) ? $"netsh falhou (código {c})." : o.Trim();
            }
            return null;
        }

        public void Flush()
        {
            if (!Infrastructure.NetworkUtil.FlushDns())
                SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("ipconfig.exe"), "/flushdns", 10_000);
        }

        public (bool Found, bool Automatic, IReadOnlyList<string> Addresses) ReadDns(string nicName)
        {
            var nic = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => string.Equals(n.Name, nicName, StringComparison.OrdinalIgnoreCase));
            if (nic == null) return (false, false, Array.Empty<string>());
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{nic.Id}");
            string ns = (k?.GetValue("NameServer") as string ?? "").Trim();
            if (string.IsNullOrWhiteSpace(ns))
                return (true, true, Array.Empty<string>());
            var addrs = ns.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => IPAddress.TryParse(s, out var ip) ? ip.ToString() : s)
                .ToList();
            return (true, false, addrs);
        }
    }

    public static string RestoreDns(AppSettings st) => RestoreDnsCore(st, RegistryDnsStore.Instance);

    internal static string RestoreDnsCore(AppSettings st, IDnsStore store)
    {
        if (st.TweakBackup.GetValueOrDefault("net.dns") is not string prev) return "O DNS não foi alterado pelo tHg.";
        var parts = prev.Split('|', 2);
        string name = parts[0], how = parts.Length > 1 ? parts[1] : "dhcp";
        // Valores vindos do settings.json: nome de adaptador seguro e só endereços IP de verdade.
        if (!IsSafeNicName(name)) return "Cópia do DNS inválida.";
        if (how != "dhcp" && how.Split(',', StringSplitOptions.RemoveEmptyEntries).Any(a => !IPAddress.TryParse(a, out _)))
            return "Cópia do DNS inválida.";

        if (how == "dhcp")
        {
            if (store.SetDhcp(name) is string err) return err;
            store.Flush();
            var reread = store.ReadDns(name);
            if (!reread.Found || !reread.Automatic)
                return $"Releitura não confirmou DNS automático em {name}.";
        }
        else
        {
            var list = how.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(a => IPAddress.Parse(a).ToString())
                .ToArray();
            if (list.Length == 0) return "Cópia do DNS inválida.";
            if (store.SetStatic(name, list) is string err) return err;
            store.Flush();
            var reread = store.ReadDns(name);
            if (!reread.Found || reread.Automatic || !DnsListsEqual(reread.Addresses, list))
                return $"Releitura não confirmou DNS restaurado em {name}.";
        }

        st.TweakBackup.Remove("net.dns");
        st.Save();
        return "";
    }

    private static bool DnsListsEqual(IReadOnlyList<string> actual, IReadOnlyList<string> expected)
    {
        if (actual.Count != expected.Count) return false;
        for (int i = 0; i < expected.Count; i++)
        {
            string aNorm = IPAddress.TryParse(actual[i], out var aIp) ? aIp.ToString() : actual[i];
            if (!string.Equals(aNorm, expected[i], StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static bool IsSafeNicName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= 256
        && name.IndexOfAny(['"', '\r', '\n', '\0']) < 0
        && !name.EndsWith('\\');

    /// <summary>DNS automático (do roteador) ou fixo, pelo registro do adaptador (NameServer vazio = automático).</summary>
    private static bool IsDnsAutomatic(NetworkInterface nic)
    {
        using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{nic.Id}");
        return string.IsNullOrWhiteSpace(k?.GetValue("NameServer") as string);
    }

    // ------------------------------------------------------------------ QoS (DSCP 46) para jogos

    private const string QosPolicies = @"SOFTWARE\Policies\Microsoft\Windows\QoS";
    /// <summary>Prefixo das políticas criadas pelo tHg: só essas são removidas.</summary>
    private const string QosPrefix = "tHg DSCP46 ";
    private const string QosTcpip = @"SYSTEM\CurrentControlSet\Services\Tcpip\QoS";
    private const string QosNla = "Do not use NLA";

    public static readonly string[] QosGames =
    {
        "cs2.exe", "VALORANT-Win64-Shipping.exe", "League of Legends.exe", "FC26.exe", "cod.exe", "FortniteClient-Win64-Shipping.exe", "r5apex.exe",
    };

    internal interface IQosStore
    {
        string? ReadNla();
        void WriteNla(string? value);
        IReadOnlyList<string> ListPolicyNames();
        Dictionary<string, string>? ReadPolicy(string policyName);
        void WritePolicy(string policyName, IReadOnlyDictionary<string, string> values);
        void DeletePolicy(string policyName);
        void RefreshGroupPolicy();
    }

    private sealed class RegistryQosStore : IQosStore
    {
        public static readonly RegistryQosStore Instance = new();

        public string? ReadNla()
        {
            using var t = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(QosTcpip, writable: false);
            return t?.GetValue(QosNla) as string;
        }

        public void WriteNla(string? value)
        {
            using var t = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(QosTcpip);
            if (value == null) t.DeleteValue(QosNla, false);
            else t.SetValue(QosNla, value, Microsoft.Win32.RegistryValueKind.String);
        }

        public IReadOnlyList<string> ListPolicyNames()
        {
            using var pol = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(QosPolicies, writable: false);
            return pol?.GetSubKeyNames() ?? Array.Empty<string>();
        }

        public Dictionary<string, string>? ReadPolicy(string policyName)
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"{QosPolicies}\{policyName}", writable: false);
            if (k == null) return null;
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var name in k.GetValueNames())
                if (k.GetValue(name) is { } v)
                    d[name] = v.ToString() ?? "";
            return d;
        }

        public void WritePolicy(string policyName, IReadOnlyDictionary<string, string> values)
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey($@"{QosPolicies}\{policyName}");
            foreach (var existing in k.GetValueNames())
                if (!values.ContainsKey(existing))
                    k.DeleteValue(existing, false);
            foreach (var (n, v) in values)
                k.SetValue(n, v, Microsoft.Win32.RegistryValueKind.String);
        }

        public void DeletePolicy(string policyName)
        {
            using var pol = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(QosPolicies, writable: true);
            pol?.DeleteSubKeyTree(policyName, false);
        }

        public void RefreshGroupPolicy()
        {
            string gpupdate = Infrastructure.ProcessRunner.SystemTool("gpupdate.exe");
            if (System.IO.File.Exists(gpupdate))
                SecurityAudit.Run(gpupdate, "/target:computer /force", 90_000);
        }
    }

    internal static bool IsKnownQosBackupKey(string key) =>
        key == "net.qos.nla"
        || (key.StartsWith("net.qos.pol.", StringComparison.Ordinal)
            && IsSafeQosPolicyName(key["net.qos.pol.".Length..]));

    private static bool IsSafeQosPolicyName(string name) =>
        name.StartsWith(QosPrefix, StringComparison.Ordinal)
        && name.Length > QosPrefix.Length
        && name.IndexOfAny(['\\', '/', '\0']) < 0
        && !name.Contains("..", StringComparison.Ordinal);

    /// <summary>Todas as políticas do tHg existem com DSCP 46?</summary>
    public static bool QosEnabled()
    {
        try
        {
            return QosGames.All(exe =>
            {
                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"{QosPolicies}\{QosPrefix}{exe}");
                return k?.GetValue("DSCP Value") as string == "46";
            });
        }
        catch { return false; }
    }

    /// <summary>
    /// Cria (ou remove) uma política de QoS por jogo que marca todo o tráfego dele com DSCP 46 (Expedited Forwarding), a
    /// mesma do gpedit "QoS baseada em política". Fora de domínio o Windows só aplica com "Do not use NLA" = 1, que fica com
    /// o valor de antes guardado ("net.qos.nla") junto com a origem das políticas alteradas ("net.qos.pol.*"). Devolve "" ou o motivo.
    /// </summary>
    public static string SetQos(bool on, AppSettings st) => SetQosCore(on, st, RegistryQosStore.Instance);

    internal static string SetQosCore(bool on, AppSettings st, IQosStore store)
    {
        try
        {
            if (on)
            {
                if (!st.TweakBackup.ContainsKey("net.qos.nla"))
                    st.TweakBackup["net.qos.nla"] = store.ReadNla() ?? "<ausente>";
                foreach (var exe in QosGames)
                {
                    string polName = $"{QosPrefix}{exe}";
                    string bk = $"net.qos.pol.{polName}";
                    if (!st.TweakBackup.ContainsKey(bk))
                    {
                        var existing = store.ReadPolicy(polName);
                        st.TweakBackup[bk] = existing == null
                            ? "<ausente>"
                            : "pre:" + System.Text.Json.JsonSerializer.Serialize(existing);
                    }
                }
                st.Save();

                store.WriteNla("1");
                foreach (var exe in QosGames)
                {
                    var values = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["Version"] = "1.0",
                        ["Application Name"] = exe,
                        ["Protocol"] = "*",
                        ["Local Port"] = "*",
                        ["Local IP"] = "*",
                        ["Local IP Prefix Length"] = "*",
                        ["Remote Port"] = "*",
                        ["Remote IP"] = "*",
                        ["Remote IP Prefix Length"] = "*",
                        ["DSCP Value"] = "46",
                        ["Throttle Rate"] = "-1",
                    };
                    store.WritePolicy($"{QosPrefix}{exe}", values);
                }
                store.RefreshGroupPolicy();
                return "";
            }
            var errors = RestoreQosCore(st, store);
            return string.Join("; ", errors);
        }
        catch (Exception ex) { return ex.Message; }
    }

    internal static IReadOnlyList<string> RestoreQos(AppSettings st) => RestoreQosCore(st, RegistryQosStore.Instance);

    internal static IReadOnlyList<string> RestoreQosCore(AppSettings st, IQosStore store)
    {
        var failed = new List<string>();
        bool changed = false;
        bool attemptedWrite = false;

        var polKeys = st.TweakBackup.Keys
            .Where(k => k.StartsWith("net.qos.pol.", StringComparison.Ordinal))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        foreach (var bk in polKeys)
        {
            string polName = bk["net.qos.pol.".Length..];
            if (!IsSafeQosPolicyName(polName))
            {
                failed.Add($"Política QoS inválida: {polName}");
                continue;
            }

            string? prev = st.TweakBackup.GetValueOrDefault(bk);
            try
            {
                var cur = store.ReadPolicy(polName);
                if (prev == "<ausente>")
                {
                    if (cur == null)
                    {
                        st.TweakBackup.Remove(bk);
                        changed = true;
                        continue;
                    }
                    if (!IsThgDscpPolicy(cur))
                    {
                        failed.Add($"Política {polName} foi modificada fora do tHg e foi preservada.");
                        continue;
                    }
                    attemptedWrite = true;
                    store.DeletePolicy(polName);
                    if (store.ReadPolicy(polName) == null)
                    {
                        st.TweakBackup.Remove(bk);
                        changed = true;
                    }
                    else
                    {
                        failed.Add($"Não foi possível confirmar a remoção da política {polName}.");
                    }
                }
                else if (prev != null && prev.StartsWith("pre:", StringComparison.Ordinal))
                {
                    var orig = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(prev["pre:".Length..]);
                    if (orig == null)
                    {
                        failed.Add($"Cópia inválida da política {polName}.");
                        continue;
                    }
                    if (cur != null && !IsThgDscpPolicy(cur) && !PoliciesEqual(cur, orig))
                    {
                        failed.Add($"Política {polName} foi modificada fora do tHg e foi preservada.");
                        continue;
                    }
                    attemptedWrite = true;
                    store.WritePolicy(polName, orig);
                    var reread = store.ReadPolicy(polName);
                    if (PoliciesEqual(reread, orig))
                    {
                        st.TweakBackup.Remove(bk);
                        changed = true;
                    }
                    else
                    {
                        failed.Add($"Não foi possível confirmar a restauração da política {polName}.");
                    }
                }
                else
                {
                    failed.Add($"Cópia inválida da política {polName}.");
                }
            }
            catch (Exception ex)
            {
                Infrastructure.AppLog.Warn("rede", $"Restaurar QoS ({polName}): {ex.Message}");
                failed.Add($"{polName}: {ex.Message}");
            }
        }

        // Compatibilidade com backups anteriores à 4.0 que só guardavam "net.qos.nla":
        // só remove políticas que correspondem exatamente à assinatura criada pelo tHg.
        if (polKeys.Count == 0 && st.TweakBackup.ContainsKey("net.qos.nla"))
        {
            foreach (var polName in store.ListPolicyNames().Where(n => IsSafeQosPolicyName(n)).ToList())
            {
                try
                {
                    var cur = store.ReadPolicy(polName);
                    if (cur != null && IsThgDscpPolicy(cur) && QosGames.Any(g => polName == QosPrefix + g))
                    {
                        attemptedWrite = true;
                        store.DeletePolicy(polName);
                        if (store.ReadPolicy(polName) != null)
                            failed.Add($"Não foi possível confirmar a remoção da política {polName}.");
                    }
                }
                catch (Exception ex)
                {
                    Infrastructure.AppLog.Warn("rede", $"Restaurar QoS legado ({polName}): {ex.Message}");
                    failed.Add($"{polName}: {ex.Message}");
                }
            }
        }

        if (st.TweakBackup.TryGetValue("net.qos.nla", out var prevNla))
        {
            try
            {
                string? targetNla = prevNla is null or "<ausente>" ? null : prevNla;
                attemptedWrite = true;
                store.WriteNla(targetNla);
                string? rereadNla = store.ReadNla();
                if (string.Equals(rereadNla, targetNla, StringComparison.Ordinal))
                {
                    st.TweakBackup.Remove("net.qos.nla");
                    changed = true;
                }
                else
                {
                    failed.Add("Não foi possível confirmar a restauração de Do not use NLA (QoS).");
                }
            }
            catch (Exception ex)
            {
                Infrastructure.AppLog.Warn("rede", $"Restaurar QoS NLA: {ex.Message}");
                failed.Add($"NLA QoS: {ex.Message}");
            }
        }

        foreach (var unknown in st.TweakBackup.Keys
            .Where(k => k.StartsWith("net.qos.", StringComparison.Ordinal) && !IsKnownQosBackupKey(k))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList())
        {
            failed.Add($"Sem restaurador disponível para: {unknown}");
        }

        if (changed) st.Save();
        if (attemptedWrite)
            try { store.RefreshGroupPolicy(); } catch (Exception ex) { Infrastructure.AppLog.Warn("rede", $"gpupdate QoS: {ex.Message}"); }

        return failed;
    }

    private static bool IsThgDscpPolicy(IReadOnlyDictionary<string, string> policy) =>
        policy.GetValueOrDefault("DSCP Value") == "46"
        && policy.TryGetValue("Application Name", out var app)
        && !string.IsNullOrWhiteSpace(app);

    private static bool PoliciesEqual(IReadOnlyDictionary<string, string>? a, IReadOnlyDictionary<string, string>? b)
    {
        if (a == null || b == null) return a == null && b == null;
        if (a.Count != b.Count) return false;
        foreach (var (k, v) in a)
            if (!b.TryGetValue(k, out var bv) || !string.Equals(v, bv, StringComparison.Ordinal))
                return false;
        return true;
    }
}
