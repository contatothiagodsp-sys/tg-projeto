using System.IO;
using ThgOptimization.Core.Performance;
using ThgOptimization.ViewModels;
using ThgOptimization.Views.Pages;
using Xunit;

namespace ThgOptimization.Tests;

public sealed class NetDnsTests
{
    private sealed class SimNic
    {
        public string Id { get; init; } = "";
        public string Name { get; set; } = "";
        public bool SupportsV4 { get; set; } = true;
        public bool SupportsV6 { get; set; } = true;
        public bool V4Auto { get; set; } = true;
        public List<string> V4Addrs { get; set; } = new();
        public bool V6Auto { get; set; } = true;
        public List<string> V6Addrs { get; set; } = new();
    }

    private sealed class FakeDnsStore : NetExtra.IDnsStore
    {
        public readonly List<SimNic> Nics = new();
        public string? ActiveNicId;
        public readonly List<string> Events = new();
        public Action? BeforePrimaryWrite;
        public Action? BeforeSecondaryWrite;
        public string? FailPrimaryOnNicName;
        public string? FailSecondaryOnNicName;
        public string? FailDhcpOnNicName;
        public bool DropSecondarySilently;
        public bool FailReadOnV6;

        public NetExtra.DnsAdapter? GetActiveAdapter() =>
            Nics.FirstOrDefault(n => n.Id == ActiveNicId) is { } n ? new(n.Id, n.Name) : null;

        public IReadOnlyList<NetExtra.DnsAdapter> ListAdapters() =>
            Nics.Select(n => new NetExtra.DnsAdapter(n.Id, n.Name)).ToList();

        public bool SupportsFamily(string nicId, NetExtra.DnsFamily family)
        {
            var nic = Nics.FirstOrDefault(n => n.Id == nicId);
            if (nic == null) return false;
            return family == NetExtra.DnsFamily.Ipv6 ? nic.SupportsV6 : nic.SupportsV4;
        }

        public (bool Found, bool Automatic, IReadOnlyList<string> Addresses) ReadDns(string nicId, NetExtra.DnsFamily family)
        {
            var nic = Nics.FirstOrDefault(n => n.Id == nicId);
            if (nic == null) return (false, false, Array.Empty<string>());
            if (family == NetExtra.DnsFamily.Ipv6)
            {
                if (!nic.SupportsV6 || FailReadOnV6) return (false, false, Array.Empty<string>());
                return (true, nic.V6Auto, nic.V6Addrs.ToList());
            }
            if (!nic.SupportsV4) return (false, false, Array.Empty<string>());
            return (true, nic.V4Auto, nic.V4Addrs.ToList());
        }

        public string? SetDhcp(string nicName, NetExtra.DnsFamily family)
        {
            Events.Add($"dhcp:{nicName}:{family}");
            var nic = Nics.FirstOrDefault(n => string.Equals(n.Name, nicName, StringComparison.OrdinalIgnoreCase));
            if (nic == null) return $"Adaptador '{nicName}' não encontrado.";
            if (FailDhcpOnNicName == nicName) return "recusado no dhcp";
            if (family == NetExtra.DnsFamily.Ipv6) { nic.V6Auto = true; nic.V6Addrs.Clear(); }
            else { nic.V4Auto = true; nic.V4Addrs.Clear(); }
            return null;
        }

        public string? SetStatic(string nicName, NetExtra.DnsFamily family, IReadOnlyList<string> addresses)
        {
            Events.Add($"static:{nicName}:{family}:{string.Join(",", addresses)}");
            var nic = Nics.FirstOrDefault(n => string.Equals(n.Name, nicName, StringComparison.OrdinalIgnoreCase));
            if (nic == null) return $"Adaptador '{nicName}' não encontrado.";

            BeforePrimaryWrite?.Invoke();
            if (FailPrimaryOnNicName == nicName) return "erro no DNS primário";

            if (family == NetExtra.DnsFamily.Ipv6)
            {
                nic.V6Auto = false;
                nic.V6Addrs = new List<string> { addresses[0] };
            }
            else
            {
                nic.V4Auto = false;
                nic.V4Addrs = new List<string> { addresses[0] };
            }

            if (addresses.Count > 1)
            {
                BeforeSecondaryWrite?.Invoke();
                if (FailSecondaryOnNicName == nicName) return "erro no DNS secundário";
                if (!DropSecondarySilently)
                {
                    if (family == NetExtra.DnsFamily.Ipv6) nic.V6Addrs.AddRange(addresses.Skip(1));
                    else nic.V4Addrs.AddRange(addresses.Skip(1));
                }
            }
            return null;
        }

        public void Flush() => Events.Add("flush");
    }

    private sealed class CrashAbortException : Exception { }

    [Fact]
    public void L007_chaves_por_interface_e_familia_entram_no_grupo_dns_e_ativam_HasDnsBackup()
    {
        Assert.Equal(RecoveryCenter.Dns, RecoveryCenter.GroupOf("net.dns.{id-1}.ipv4"));
        Assert.Equal(RecoveryCenter.Dns, RecoveryCenter.GroupOf("net.dns.{id-1}.ipv6"));
        Assert.True(WindowsTweaks.IsOtherPageKey("net.dns.{id-1}.ipv4"));

        var items = RecoveryCenter.Items(new[] { "net.dns.{id-1}.ipv4", "net.dns.{id-2}.ipv6" });
        Assert.Equal(2, items.Single(i => i.Id == RecoveryCenter.Dns).Count);
        Assert.Equal(0, items.Single(i => i.Id == RecoveryCenter.Windows).Count);

        var s = new AppSettings();
        s.TweakBackup["net.dns.{id-1}.ipv4"] = "dhcp";
        Assert.True(HardwarePage.NetFor(s).HasDnsBackup());
    }

    [Fact]
    public void L007_duas_placas_dhcp_e_fixo_com_nome_alterado_restauram_listas_originais()
    {
        var nic1 = new SimNic { Id = "{NIC-WIFI-1}", Name = "Wi-Fi", V4Auto = true };
        var nic2 = new SimNic { Id = "{NIC-ETH-2}", Name = "Ethernet", V4Auto = false, V4Addrs = new() { "10.0.0.10", "10.0.0.11" } };
        var store = new FakeDnsStore { Nics = { nic1, nic2 }, ActiveNicId = nic1.Id };
        var s = new AppSettings();

        bool savedBeforeWrite = false;
        store.BeforePrimaryWrite = () =>
        {
            if (store.ActiveNicId == nic1.Id)
                savedBeforeWrite = s.TweakBackup.GetValueOrDefault($"net.dns.{nic1.Id}.ipv4") == "dhcp";
        };

        Assert.Equal("", NetExtra.SetDnsCore("1.1.1.1", "1.0.0.1", s, store));
        Assert.True(savedBeforeWrite);
        Assert.Equal(new[] { "1.1.1.1", "1.0.0.1" }, nic1.V4Addrs);

        // Troca de adaptador ativo para a placa 2 (IP fixo) e aplica outro DNS.
        store.ActiveNicId = nic2.Id;
        Assert.Equal("", NetExtra.SetDnsCore("8.8.8.8", "8.8.4.4", s, store));
        Assert.Equal("dhcp", s.TweakBackup[$"net.dns.{nic1.Id}.ipv4"]);
        Assert.Equal("10.0.0.10,10.0.0.11", s.TweakBackup[$"net.dns.{nic2.Id}.ipv4"]);

        // Reaplicar outro DNS na mesma placa 2 não sobrescreve o original de 10.0.0.10/11.
        Assert.Equal("", NetExtra.SetDnsCore("9.9.9.9", "149.112.112.112", s, store));
        Assert.Equal("10.0.0.10,10.0.0.11", s.TweakBackup[$"net.dns.{nic2.Id}.ipv4"]);

        // Usuário renomeia as duas placas no Windows antes de desfazer.
        nic1.Name = "Wi-Fi Casa";
        nic2.Name = "Cabo Principal";

        Assert.Equal("", NetExtra.RestoreDnsCore(s, store));
        Assert.True(nic1.V4Auto);
        Assert.Empty(nic1.V4Addrs);
        Assert.False(nic2.V4Auto);
        Assert.Equal(new[] { "10.0.0.10", "10.0.0.11" }, nic2.V4Addrs);
        Assert.False(NetExtra.HasDnsBackup(s));
    }

    [Fact]
    public void L007_erro_ou_divergencia_no_dns_secundario_falha_mantendo_copia_e_permite_voltar()
    {
        var nic = new SimNic { Id = "{NIC-1}", Name = "Ethernet", V4Auto = false, V4Addrs = new() { "192.168.15.1", "192.168.15.2" } };
        var store = new FakeDnsStore { Nics = { nic }, ActiveNicId = nic.Id, FailSecondaryOnNicName = "Ethernet" };
        var s = new AppSettings();

        string err = NetExtra.SetDnsCore("1.1.1.1", "1.0.0.1", s, store);
        Assert.NotEmpty(err);
        Assert.Contains("secundário", err);
        Assert.Equal("192.168.15.1,192.168.15.2", s.TweakBackup[$"net.dns.{nic.Id}.ipv4"]);
        Assert.True(NetExtra.HasDnsBackup(s));

        // Sem erro explícito do netsh, mas secundário não aparece na releitura -> acusa erro e mantém cópia.
        store.FailSecondaryOnNicName = null;
        store.DropSecondarySilently = true;
        string errReread = NetExtra.SetDnsCore("1.1.1.1", "1.0.0.1", s, store);
        Assert.NotEmpty(errReread);
        Assert.True(NetExtra.HasDnsBackup(s));

        // Restauração devolve exatamente a lista original.
        store.DropSecondarySilently = false;
        Assert.Equal("", NetExtra.RestoreDnsCore(s, store));
        Assert.Equal(new[] { "192.168.15.1", "192.168.15.2" }, nic.V4Addrs);
        Assert.False(NetExtra.HasDnsBackup(s));
    }

    [Fact]
    public void L007_interrupcao_em_cada_etapa_e_nova_carga_recuperam_lista_original_em_cada_placa()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thg-l007-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var vault = Infrastructure.CryptoVault.ForDirectory(dir, "S-1-5-21-l007");
            var nic1 = new SimNic { Id = "{NIC-A}", Name = "Cabo", V4Auto = false, V4Addrs = new() { "172.16.0.1", "172.16.0.2" } };
            var nic2 = new SimNic { Id = "{NIC-B}", Name = "Wi-Fi", V4Auto = true };
            var store = new FakeDnsStore { Nics = { nic1, nic2 }, ActiveNicId = nic1.Id };

            // Etapa 1: falha ao salvar a cópia antes de mudar -> não escreve nada na placa!
            var s0 = new AppSettings();
            string saveErr = NetExtra.SetDnsCore("1.1.1.1", "1.0.0.1", s0, store, () => throw new IOException("disco cheio"));
            Assert.NotEmpty(saveErr);
            Assert.Equal(new[] { "172.16.0.1", "172.16.0.2" }, nic1.V4Addrs);
            Assert.False(NetExtra.HasDnsBackup(s0));

            // Etapa 2: salva a cópia no disco, cai antes mesmo de aplicar o DNS primário.
            var s1 = new AppSettings();
            store.BeforePrimaryWrite = () => throw new CrashAbortException();
            Assert.Throws<CrashAbortException>(() => NetExtra.SetDnsCore("1.1.1.1", "1.0.0.1", s1, store, () => s1.SaveTo(dir, vault)));
            store.BeforePrimaryWrite = null;

            var reload1 = AppSettings.LoadFrom(dir, vault);
            Assert.Equal("172.16.0.1,172.16.0.2", reload1.TweakBackup[$"net.dns.{nic1.Id}.ipv4"]);
            Assert.Equal("", NetExtra.RestoreDnsCore(reload1, store, () => reload1.SaveTo(dir, vault)));
            Assert.Equal(new[] { "172.16.0.1", "172.16.0.2" }, nic1.V4Addrs);

            // Etapa 3: aplica primário na placa 1 e cai antes do secundário; placa 2 fica em seguida com DHCP.
            store.BeforeSecondaryWrite = () => throw new CrashAbortException();
            Assert.Throws<CrashAbortException>(() => NetExtra.SetDnsCore("1.1.1.1", "1.0.0.1", reload1, store, () => reload1.SaveTo(dir, vault)));
            store.BeforeSecondaryWrite = null;
            Assert.Equal(new[] { "1.1.1.1" }, nic1.V4Addrs);

            var reload2 = AppSettings.LoadFrom(dir, vault);
            store.ActiveNicId = nic2.Id;
            Assert.Equal("", NetExtra.SetDnsCore("8.8.8.8", "8.8.4.4", reload2, store, () => reload2.SaveTo(dir, vault)));

            // Etapa 4: interrupção no meio da restauração (placa 1 falha no static ou processo cai após placa 1).
            store.FailPrimaryOnNicName = "Cabo";
            string partialErr = NetExtra.RestoreDnsCore(reload2, store, () => reload2.SaveTo(dir, vault));
            Assert.NotEmpty(partialErr);
            store.FailPrimaryOnNicName = null;

            var reload3 = AppSettings.LoadFrom(dir, vault);
            Assert.True(reload3.TweakBackup.ContainsKey($"net.dns.{nic1.Id}.ipv4"));
            Assert.False(reload3.TweakBackup.ContainsKey($"net.dns.{nic2.Id}.ipv4")); // placa 2 já confirmada e removida
            Assert.True(nic2.V4Auto);

            // Retomada após nova carga conclui a placa 1.
            Assert.Equal("", NetExtra.RestoreDnsCore(reload3, store, () => reload3.SaveTo(dir, vault)));
            var reloadFinal = AppSettings.LoadFrom(dir, vault);
            Assert.False(NetExtra.HasDnsBackup(reloadFinal));
            Assert.Equal(new[] { "172.16.0.1", "172.16.0.2" }, nic1.V4Addrs);
            Assert.True(nic2.V4Auto);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void L007_recusa_familia_sem_ida_e_volta_garantida_e_separa_ipv4_de_ipv6()
    {
        var nic = new SimNic
        {
            Id = "{NIC-DUAL}",
            Name = "Ethernet",
            SupportsV4 = true,
            SupportsV6 = false, // sem suporte garantido a IPv6
            V4Auto = true,
        };
        var store = new FakeDnsStore { Nics = { nic }, ActiveNicId = nic.Id };
        var s = new AppSettings();

        // Famílias misturadas são recusadas antes de ler ou gravar.
        string mixedErr = NetExtra.SetDnsCore("1.1.1.1", "2606:4700:4700::1001", s, store);
        Assert.NotEmpty(mixedErr);
        Assert.False(NetExtra.HasDnsBackup(s));
        Assert.Empty(store.Events);

        // IPv6 sem garantia de ida e volta é recusado sem alterar nada.
        string v6Unsupported = NetExtra.SetDnsCore("2606:4700:4700::1111", "2606:4700:4700::1001", s, store);
        Assert.NotEmpty(v6Unsupported);
        Assert.Contains("IPv6", v6Unsupported);
        Assert.False(NetExtra.HasDnsBackup(s));
        Assert.Empty(store.Events);

        // Quando ReadDns falha na leitura inicial (mesmo com SupportsV6=true), também recusa antes de gravar.
        nic.SupportsV6 = true;
        store.FailReadOnV6 = true;
        string v6ReadFail = NetExtra.SetDnsCore("2606:4700:4700::1111", "2606:4700:4700::1001", s, store);
        Assert.NotEmpty(v6ReadFail);
        Assert.False(NetExtra.HasDnsBackup(s));
        store.FailReadOnV6 = false;

        // Habilitando IPv6 com ida e volta garantida, IPv4 e IPv6 convivem na mesma placa e voltam cada um na sua família.
        nic.V6Auto = false;
        nic.V6Addrs = new() { "2001:4860:4860::8888", "2001:4860:4860::8844" };

        Assert.Equal("", NetExtra.SetDnsCore("1.1.1.1", "1.0.0.1", s, store));
        Assert.Equal("", NetExtra.SetDnsCore("2606:4700:4700::1111", "2606:4700:4700::1001", s, store));
        Assert.Equal("dhcp", s.TweakBackup[$"net.dns.{nic.Id}.ipv4"]);
        Assert.Equal("2001:4860:4860::8888,2001:4860:4860::8844", s.TweakBackup[$"net.dns.{nic.Id}.ipv6"]);

        // Falha ao voltar para DHCP conserva a chave IPv4 enquanto a IPv6 é confirmada e removida.
        store.FailDhcpOnNicName = nic.Name;
        string dhcpFail = NetExtra.RestoreDnsCore(s, store);
        Assert.NotEmpty(dhcpFail);
        Assert.True(s.TweakBackup.ContainsKey($"net.dns.{nic.Id}.ipv4"));
        Assert.False(s.TweakBackup.ContainsKey($"net.dns.{nic.Id}.ipv6"));
        store.FailDhcpOnNicName = null;

        Assert.Equal("", NetExtra.RestoreDnsCore(s, store));
        Assert.True(nic.V4Auto);
        Assert.False(nic.V6Auto);
        Assert.Equal(new[] { "2001:4860:4860::8888", "2001:4860:4860::8844" }, nic.V6Addrs);
        Assert.False(NetExtra.HasDnsBackup(s));
    }

    [Fact]
    public void L007_copia_antiga_so_e_migrada_quando_inequivoca()
    {
        // Caso 1: ambíguo (duas placas com mesmo nome "Ethernet") -> NÃO migra e NÃO apaga "net.dns".
        var dupStore = new FakeDnsStore
        {
            Nics =
            {
                new SimNic { Id = "{ID-1}", Name = "Ethernet" },
                new SimNic { Id = "{ID-2}", Name = "Ethernet" },
            },
            ActiveNicId = "{ID-1}",
        };
        var sAmb = new AppSettings();
        sAmb.TweakBackup["net.dns"] = "Ethernet|1.1.1.1,1.0.0.1";
        string ambErr = NetExtra.RestoreDnsCore(sAmb, dupStore);
        Assert.NotEmpty(ambErr);
        Assert.Contains("ambígua", ambErr);
        Assert.Equal("Ethernet|1.1.1.1,1.0.0.1", sAmb.TweakBackup["net.dns"]);

        // Caso 2: placa ausente -> NÃO migra e NÃO apaga "net.dns".
        var sMissing = new AppSettings();
        sMissing.TweakBackup["net.dns"] = "Inexistente|dhcp";
        string missErr = NetExtra.RestoreDnsCore(sMissing, dupStore);
        Assert.NotEmpty(missErr);
        Assert.Equal("Inexistente|dhcp", sMissing.TweakBackup["net.dns"]);

        // Caso 3: inequívoco (exatamente 1 placa com o nome) -> migra para net.dns.{id}.ipv4 e restaura.
        var uniqStore = new FakeDnsStore
        {
            Nics = { new SimNic { Id = "{UNIQ-1}", Name = "Ethernet", V4Auto = false, V4Addrs = new() { "8.8.8.8" } } },
            ActiveNicId = "{UNIQ-1}",
        };
        var sOk = new AppSettings();
        sOk.TweakBackup["net.dns"] = "Ethernet|1.1.1.1,1.0.0.1";
        Assert.Equal("", NetExtra.RestoreDnsCore(sOk, uniqStore));
        Assert.Equal(new[] { "1.1.1.1", "1.0.0.1" }, uniqStore.Nics[0].V4Addrs);
        Assert.False(NetExtra.HasDnsBackup(sOk));
    }

    [Fact]
    public void L007_central_de_restauracao_preserva_chave_desconhecida_de_dns_e_viewmodel_atualiza_CanRestoreDns()
    {
        var s = new AppSettings();
        s.TweakBackup["net.dns.desconhecido"] = "valor";
        var res = RecoveryCenter.RestoreGroup(RecoveryCenter.Dns, s);
        Assert.False(res.AllRestored);
        Assert.Equal(1, res.PendingCount);
        Assert.Contains("net.dns.desconhecido", res.UnknownKeys);
        Assert.Equal("valor", s.TweakBackup["net.dns.desconhecido"]);

        var vm = new NetViewModel(new NetServices(
            _ => Task.FromResult(new List<ServerPing>()),
            _ => Task.FromResult(new List<DnsResult>()),
            (_, _) => "",
            () => "",
            () => NetExtra.HasDnsBackup(s),
            () => false,
            _ => "",
            () => true));
        Assert.True(vm.CanRestoreDns);
    }
}
