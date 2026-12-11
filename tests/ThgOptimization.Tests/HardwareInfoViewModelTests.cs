using System.Net.Sockets;
using Avalonia;
using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Abas Sistema, Placa de vídeo, Discos e Rede com serviços falsos: sem WMI, NVML, S.M.A.R.T. ou rede real.</summary>
public class HardwareInfoViewModelTests
{
    private sealed class Fake
    {
        public List<InfoNode> SystemInfo = new();
        public List<InfoNode> CollectedSystemInfo = new();
        public IReadOnlyList<InfoNode>? LastSavedSystemInfo;
        public List<GpuInfo> Gpus = new();
        public Func<string, string?> SpecLookup = _ => null;
        public List<DiskHealthCard> Disks = new();
        public Func<Action<string>, Task<IReadOnlyList<DiskHealthCard>>> NetworkTest =
            _ => Task.FromResult<IReadOnlyList<DiskHealthCard>>([]);
        public int OpenDduCalls;

        public HardwareInfoViewModel Vm() => new(new HardwareInfoServices(
            () => SystemInfo,
            () => CollectedSystemInfo,
            info => { LastSavedSystemInfo = info; SystemInfo = info.ToList(); },
            () => Gpus,
            name => SpecLookup(name),
            () => Disks,
            onStatus => NetworkTest(onStatus),
            () => OpenDduCalls++));
    }

    private static InfoNode MakeCategory(string header, int itemCount)
    {
        var cat = new InfoNode { Header = header };
        for (int i = 1; i <= itemCount; i++)
            cat.Add($"Item {i}", $"Valor {i}");
        return cat;
    }

    [Fact]
    public void Sistema_equilibra_duas_colunas_por_numero_de_linhas()
    {
        var f = new Fake
        {
            // Categoria grande (weight = 2 + 5 = 7) vai para a esquerda (0 <= 0).
            // As três menores (weight = 2 + 1 = 3 cada) vão para a direita enquanto left > right (7 > 0, 7 > 3, 7 > 6).
            SystemInfo =
            [
                MakeCategory("Placa-mãe", 5),
                MakeCategory("BIOS", 1),
                MakeCategory("Memória", 1),
                MakeCategory("Áudio", 1),
            ]
        };

        var vm = f.Vm();
        vm.RenderSystem();

        Assert.Equal(new[] { "Placa-mãe" }, vm.SystemLeft.Select(c => c.Header));
        Assert.Equal(new[] { "BIOS", "Memória", "Áudio" }, vm.SystemRight.Select(c => c.Header));
        Assert.Equal(5, vm.SystemLeft[0].Lines.Count);
    }

    [Fact]
    public void Sistema_achata_arvore_com_recuo_e_flags_de_grupo_e_item()
    {
        var root = new InfoNode { Header = "Memória" };
        root.Add("Total", "32 GB");
        var slot = root.Add("Slot A2");
        var timings = slot.Add("Tempos");
        timings.Add("CL", "30");

        var f = new Fake { SystemInfo = [root] };
        var vm = f.Vm();
        vm.RenderSystem();

        var lines = Assert.Single(vm.SystemLeft).Lines;
        Assert.Equal(4, lines.Count);

        // Profundidade 0: item direto
        Assert.Equal("Total: 32 GB", lines[0].Text);
        Assert.False(lines[0].IsGroup);
        Assert.False(lines[0].IsSection);
        Assert.True(lines[0].IsItem);
        Assert.Equal(new Thickness(0, 0, 0, 0), lines[0].Indent);

        // Profundidade 0: grupo
        Assert.Equal("Slot A2", lines[1].Text);
        Assert.True(lines[1].IsGroup);
        Assert.False(lines[1].IsSection);
        Assert.False(lines[1].IsItem);
        Assert.Equal(0, lines[1].Indent.Left);
        Assert.Equal(4, lines[1].Indent.Top);

        // Profundidade 1: subgrupo
        Assert.Equal("Tempos", lines[2].Text);
        Assert.True(lines[2].IsGroup);
        Assert.False(lines[2].IsItem);
        Assert.Equal(12, lines[2].Indent.Left);
        Assert.Equal(4, lines[2].Indent.Top);

        // Profundidade 2: folha
        Assert.Equal("CL: 30", lines[3].Text);
        Assert.False(lines[3].IsGroup);
        Assert.False(lines[3].IsSection);
        Assert.True(lines[3].IsItem);
        Assert.Equal(24, lines[3].Indent.Left);
        Assert.Equal(0, lines[3].Indent.Top);
    }

    [Fact]
    public async Task Atualizar_sistema_coleta_salva_e_renderiza()
    {
        var f = new Fake
        {
            SystemInfo = [MakeCategory("Antigo", 1)],
            CollectedSystemInfo = [MakeCategory("Novo A", 2), MakeCategory("Novo B", 1)],
        };
        var vm = f.Vm();
        vm.RenderSystem();
        Assert.Equal(new[] { "Antigo" }, vm.SystemLeft.Select(c => c.Header));

        await vm.RefreshSystemCommand.ExecuteAsync(null);

        Assert.NotNull(f.LastSavedSystemInfo);
        Assert.Equal(new[] { "Novo A" }, vm.SystemLeft.Select(c => c.Header));
        Assert.Equal(new[] { "Novo B" }, vm.SystemRight.Select(c => c.Header));
    }

    [Fact]
    public void Placa_de_video_vazia_e_com_secoes_e_subtitulo()
    {
        var f = new Fake();
        var vm = f.Vm();

        vm.RenderGpus();
        Assert.True(vm.NoGpus);
        Assert.Empty(vm.Gpus);

        var gpu1 = new GpuInfo { Name = "RTX 4070", Vendor = "NVIDIA", Subtitle = "AD104 · 12 GB" };
        var sec = new InfoNode { Header = "IDENTIFICAÇÃO" };
        sec.Add("Driver", "566.36");
        gpu1.Sections.Add(sec);

        var gpu2 = new GpuInfo { Name = "Intel UHD", Vendor = "Intel", Subtitle = "" };

        f.Gpus = [gpu1, gpu2];
        vm.RenderGpus();

        Assert.False(vm.NoGpus);
        Assert.Equal(2, vm.Gpus.Count);
        Assert.True(vm.Gpus[0].HasSubtitle);
        Assert.False(vm.Gpus[1].HasSubtitle);

        Assert.Equal(2, vm.Gpus[0].Lines.Count);
        Assert.Equal("IDENTIFICAÇÃO", vm.Gpus[0].Lines[0].Text);
        Assert.True(vm.Gpus[0].Lines[0].IsSection);
        Assert.False(vm.Gpus[0].Lines[0].IsGroup);
        Assert.False(vm.Gpus[0].Lines[0].IsItem);
        Assert.Equal(new Thickness(0, 6, 0, 0), vm.Gpus[0].Lines[0].Indent);

        Assert.Equal("Driver: 566.36", vm.Gpus[0].Lines[1].Text);
        Assert.True(vm.Gpus[0].Lines[1].IsItem);
    }

    [Fact]
    public void Busca_de_especificacao_cobre_curta_nao_encontrada_e_encontrada()
    {
        var f = new Fake
        {
            SpecLookup = name => name.Equals("RTX 4070", StringComparison.OrdinalIgnoreCase)
                ? "RTX 4070 · 5888 CUDA · 12 GB GDDR6X"
                : null
        };
        var vm = f.Vm();

        vm.SpecQuery = " RX ";
        vm.SpecLookupCommand.Execute(null);
        Assert.Equal("Digite o nome da placa, por exemplo RTX 4070 ou RX 7800 XT.", vm.SpecResult);

        vm.SpecQuery = "  RTX 9999  ";
        vm.SpecLookupCommand.Execute(null);
        Assert.Equal("Não encontrei \"RTX 9999\" no banco de especificações.", vm.SpecResult);

        vm.SpecQuery = "RTX 4070";
        vm.SpecLookupCommand.Execute(null);
        Assert.Equal("RTX 4070 · 5888 CUDA · 12 GB GDDR6X", vm.SpecResult);
    }

    [Fact]
    public void Abrir_ddu_chama_servico()
    {
        var f = new Fake();
        var vm = f.Vm();

        vm.OpenDduCommand.Execute(null);
        Assert.Equal(1, f.OpenDduCalls);
    }

    [Theory]
    [InlineData("Crítico", "Bad", false, false, true)]
    [InlineData("CRÍTICO", "Bad", false, false, true)]
    [InlineData("Ruim", "Bad", false, false, true)]
    [InlineData("Alerta", "Bad", false, false, true)]
    [InlineData("Atenção", "Warn", false, true, false)]
    [InlineData("Médio", "Warn", false, true, false)]
    [InlineData("Bom", "Ok", true, false, false)]
    [InlineData("SAUDÁVEL", "Ok", true, false, false)]
    [InlineData("SEM DADOS", "Ok", true, false, false)]
    public void Veredito_define_tom_e_bandeiras_do_cartao(string verdict, string expectedTone, bool isOk, bool isWarn, bool isBad)
    {
        Assert.Equal(expectedTone, HardwareInfoViewModel.VerdictTone(verdict));

        var row = new HealthRow(verdict, "Disco", "Tudo certo");
        Assert.Equal(expectedTone, row.Tone);
        Assert.Equal(isOk, row.IsOk);
        Assert.Equal(isWarn, row.IsWarn);
        Assert.Equal(isBad, row.IsBad);
    }

    [Fact]
    public async Task Discos_carrega_cartoes_e_marca_como_carregado()
    {
        var f = new Fake
        {
            Disks =
            [
                new DiskHealthCard { Title = "NVMe Kingston", Meta = "1 TB", Verdict = DiskVerdict.Good, Reasons = "Temperatura 38 °C" },
                new DiskHealthCard { Title = "Bateria", Meta = "82% saúde", Verdict = DiskVerdict.Warning, Reasons = "Desgaste moderado" },
            ]
        };
        var vm = f.Vm();
        Assert.False(vm.DisksLoaded);

        await vm.RefreshDisksCommand.ExecuteAsync(null);

        Assert.True(vm.DisksLoaded);
        Assert.False(vm.ReadingDisks);
        Assert.Equal(2, vm.Disks.Count);
        Assert.Equal("NVMe Kingston · 1 TB", vm.Disks[0].Title);
        Assert.True(vm.Disks[0].IsOk);
        Assert.Equal("Bateria · 82% saúde", vm.Disks[1].Title);
        Assert.True(vm.Disks[1].IsWarn);
    }

    [Fact]
    public async Task Rede_sucesso_atualiza_status_progresso_e_cartoes()
    {
        var f = new Fake
        {
            NetworkTest = async onStatus =>
            {
                onStatus("Medindo ping…");
                await Task.Yield();
                return
                [
                    new DiskHealthCard { Title = "Latência", Label = "Bom", Reasons = "14 ms" },
                    new DiskHealthCard { Title = "Perda", Label = "Crítico", Reasons = "5% perdida" },
                ];
            }
        };
        var vm = f.Vm();
        var seenStatuses = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HardwareInfoViewModel.NetStatus))
                seenStatuses.Add(vm.NetStatus);
        };

        await vm.RunNetworkCommand.ExecuteAsync(null);

        Assert.False(vm.TestingNet);
        Assert.Contains("Medindo ping…", seenStatuses);
        Assert.Equal("Teste de rede concluído", vm.NetStatus);
        Assert.Equal(2, vm.Network.Count);
        Assert.True(vm.Network[0].IsOk);
        Assert.True(vm.Network[1].IsBad);
    }

    [Fact]
    public async Task Rede_falha_define_status_amigavel_e_libera_botao()
    {
        var f = new Fake
        {
            NetworkTest = _ => throw new SocketException((int)SocketError.HostUnreachable)
        };
        var vm = f.Vm();

        await vm.RunNetworkCommand.ExecuteAsync(null);

        Assert.False(vm.TestingNet);
        Assert.StartsWith("O teste de rede falhou: ", vm.NetStatus);
        Assert.Empty(vm.Network);
    }
}
