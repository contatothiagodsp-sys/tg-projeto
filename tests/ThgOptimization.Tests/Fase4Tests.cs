using ThgOptimization.Core.Performance;
using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Fase 4 sem janela e sem mexer no sistema: rede, TURBO (monitores e guias), Competitivo e a ficha da placa.</summary>
public class Fase4Tests
{
    // ------------------------------------------------------------ rede

    private sealed class NetFake
    {
        public bool Admin = true, Backup, Qos;
        public (string P, string S)? Set;
        public int Restores;
        public List<DnsResult> Dns = new()
        {
            new("Roteador", "192.168.0.1", 40, true),
            new("Cloudflare", NetExtra.PublicDns[0].Primary, 12, false),
            new("Lento", "9.9.9.9", null, false),
        };

        public NetServices Services() => new(
            _ => Task.FromResult(new List<ServerPing> { new("AWS São Paulo", "nota", 18, 1.2) }),
            _ => Task.FromResult(Dns),
            (p, s) => { Set = (p, s); Backup = true; return ""; },
            () => { Restores++; Backup = false; return ""; },
            () => Backup,
            () => Qos,
            on => { Qos = on; return ""; },
            () => Admin);
    }

    [Fact]
    public async Task Rede_mede_compara_dns_troca_e_volta()
    {
        var f = new NetFake();
        var vm = new NetViewModel(f.Services());
        await vm.MeasureCommand.ExecuteAsync(null);
        Assert.Single(vm.Servers);
        Assert.Equal("ÓTIMO", vm.Servers[0].Level);
        Assert.Contains("28 ms mais rápido", vm.StatusText);
        Assert.False(vm.Dns.Single(d => d.Name == "Roteador").CanUse);
        Assert.False(vm.Dns.Single(d => d.Name == "Lento").CanUse);
        var cf = vm.Dns.Single(d => d.Name == "Cloudflare");
        Assert.True(cf.CanUse);

        await vm.UseDnsCommand.ExecuteAsync(cf);
        Assert.Equal(NetExtra.PublicDns[0].Primary, f.Set!.Value.P);
        Assert.True(vm.CanRestoreDns);
        await vm.RestoreDnsCommand.ExecuteAsync(null);
        Assert.Equal(1, f.Restores);
        Assert.False(vm.CanRestoreDns);
    }

    [Fact]
    public async Task Rede_sem_admin_nao_troca_e_qos_alterna()
    {
        var f = new NetFake { Admin = false };
        var vm = new NetViewModel(f.Services());
        await vm.MeasureCommand.ExecuteAsync(null);
        await vm.UseDnsCommand.ExecuteAsync(vm.Dns[1]);
        Assert.Null(f.Set);
        Assert.Contains("administrador", vm.StatusText);

        f.Admin = true;
        await vm.LoadAsync();
        Assert.Contains("Desligado", vm.QosText);
        await vm.ToggleQosCommand.ExecuteAsync(null);
        Assert.True(f.Qos);
        Assert.Contains("Ativo", vm.QosText);
    }

    [Fact]
    public void Veredito_do_dns()
    {
        Assert.Contains("Nenhum DNS", NetViewModel.Verdict(new[] { new DnsResult("a", "1.1.1.1", null, true) }));
        Assert.Contains("já está entre", NetViewModel.Verdict(new[] { new DnsResult("a", "x", 10, true), new DnsResult("b", "y", 8, false) }));
    }

    // ------------------------------------------------------------ TURBO

    private sealed class TurboFake
    {
        public List<DisplayState> Displays = new() { new(@"\\.\DISPLAY1", "Monitor 165", "GPU", true, 2560, 1440, 60, 165) };
        public bool HdrSupported = true, HdrOn, ConfirmHz = true;
        public int HdrSets;

        public TurboExtrasServices Services() => new(
            () => Displays,
            _ => new VrrCapability(true, "EDID", 48, 165),
            () => new List<DisplayExtras.HdrDisplay> { new(1, 0, 1, HdrSupported, HdrOn) },
            on => { HdrSets++; HdrOn = on; return 1; },
            async (d, confirm) =>
            {
                if (!await confirm(15)) return (false, $"Taxa de {d.MaxHz} Hz revertida.");
                Displays = new() { d with { CurrentHz = d.MaxHz } };
                return (true, "");
            },
            _ => Task.FromResult(ConfirmHz),
            () => X3dGuardian.Evaluate(true, false, true, true),
            () => new HagsAdvisor.HagsRecommendation(true, "motivo", 16, "comum"),
            () => false,
            () => "2 pente(s) DDR5",
            () => "GUIA DA BIOS",
            () => true);
    }

    [Fact]
    public async Task Turbo_mostra_monitor_abaixo_da_taxa_e_sobe_com_confirmacao()
    {
        var f = new TurboFake();
        var vm = new TurboExtrasViewModel(new AppSettings(), f.Services());
        await vm.LoadAsync();
        Assert.Contains("abaixo da taxa máxima", vm.DisplayText);
        Assert.True(vm.Displays[0].CanRaise);
        Assert.Equal("Usar 165 Hz", vm.Displays[0].RaiseText);
        Assert.Contains("48 a 165 Hz", vm.VrrText);
        Assert.Contains("otimizador", vm.X3dText);
        Assert.Contains("desligado", vm.HagsText);
        Assert.Contains("auditoria TURBO", vm.HagsText);
        Assert.Equal("2 pente(s) DDR5", vm.RamText);
        Assert.Equal("GUIA DA BIOS", vm.BiosText);

        f.ConfirmHz = false;
        await vm.RaiseHzCommand.ExecuteAsync(vm.Displays[0]);
        Assert.Contains("revertida", vm.DisplayText);
        Assert.True(vm.Displays[0].CanRaise);

        f.ConfirmHz = true;
        await vm.RaiseHzCommand.ExecuteAsync(vm.Displays[0]);
        Assert.False(vm.Displays[0].CanRaise);
    }

    [Fact]
    public async Task Turbo_liga_e_desliga_o_hdr()
    {
        var f = new TurboFake();
        var vm = new TurboExtrasViewModel(new AppSettings(), f.Services());
        await vm.LoadAsync();
        Assert.True(vm.HdrAvailable);
        Assert.Equal("Ligar HDR", vm.HdrButtonText);
        await vm.ToggleHdrCommand.ExecuteAsync(null);
        Assert.True(f.HdrOn);
        Assert.Equal("Desligar HDR", vm.HdrButtonText);
    }

    [Fact]
    public void Resumo_do_timer_lista_os_jogos_sem_timer()
    {
        var s = new AppSettings();
        s.GameProfiles["CS2"] = new GameProfile { TimerResolution = "off" };
        s.GameProfiles["Elden Ring"] = new GameProfile();
        s.PendingTimerMeasurement = new PendingMeasurement { Kind = "timer", Game = "Valorant" };
        string t = TurboExtrasViewModel.TimerSummary(s);
        Assert.Contains("Sem o timer", t);
        Assert.Contains("CS2", t);
        Assert.DoesNotContain("Elden Ring", t);
        Assert.Contains("Medindo agora: Valorant", t);
    }

    // ------------------------------------------------------------ Competitivo

    private sealed class CompFake
    {
        public bool Admin = true, Prepared;
        public string? NvError;
        public int NvApplies, NvRestores;

        public CompetitiveServices Services() => new(
            _ => Prepared,
            () => { Prepared = true; return new List<string> { "CS2: prioridade Alta" }; },
            () => { Prepared = false; return 2; },
            () => NvError,
            () => new List<GamePreset>(),
            () => (true, 144),
            (p, _, _) => p.Select(_ => (bool?)(NvApplies > 0)).ToList(),
            (p, _, _) => { NvApplies++; return (p.Count(), new List<string>()); },
            () => { NvRestores++; return ""; },
            () => Admin);
    }

    [Fact]
    public async Task Competitivo_prepara_e_desfaz_os_perfis()
    {
        var f = new CompFake();
        var vm = new CompetitiveViewModel(f.Services());
        await vm.LoadAsync();
        Assert.Equal(4, vm.Profiles.Count);
        Assert.Equal("aplicado ao abrir o jogo", vm.Profiles[0].State);
        Assert.True(vm.HasNvidia);
        Assert.Contains("Nenhum jogo do catálogo", vm.NvText);

        await vm.PrepareCommand.ExecuteAsync(null);
        Assert.Equal("pronto no registro", vm.Profiles[0].State);
        Assert.Contains("CS2: prioridade Alta", vm.ProfilesText);
        await vm.RestoreProfilesCommand.ExecuteAsync(null);
        Assert.Contains("2 valor(es)", vm.ProfilesText);
        Assert.Equal("aplicado ao abrir o jogo", vm.Profiles[0].State);
    }

    [Fact]
    public async Task Competitivo_sem_nvidia_explica_e_sem_admin_nao_grava()
    {
        var f = new CompFake { NvError = "NVAPI ausente", Admin = false };
        var vm = new CompetitiveViewModel(f.Services());
        await vm.LoadAsync();
        Assert.False(vm.HasNvidia);
        Assert.Contains("NVAPI ausente", vm.NvText);
        await vm.PrepareCommand.ExecuteAsync(null);
        Assert.False(f.Prepared);
        Assert.Contains("administrador", vm.ProfilesText);
    }

    // ------------------------------------------------------------ placa de vídeo

    [Fact]
    public void Ficha_de_outra_placa_vem_do_banco()
    {
        string? t = GpuSpecDb.Describe("RTX 4070");
        Assert.NotNull(t);
        Assert.Contains("TFLOPS", t);
        Assert.Contains("Ada Lovelace", t);
        Assert.Contains("5888 shaders", t);
        Assert.Contains("7168 shaders", GpuSpecDb.Describe("rtx 4070 super"));
        Assert.Contains("RDNA 4", GpuSpecDb.Describe("RX 9070 XT"));
        Assert.Null(GpuSpecDb.Describe("placa que não existe 123"));
    }
}
