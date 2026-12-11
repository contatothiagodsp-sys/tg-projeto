using ThgOptimization.Core.Intelligence;
using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Página Jogos com serviços falsos: nada liga Boost, overlay ou abre arquivo de verdade.</summary>
public class GamesViewModelTests
{
    private sealed class Fake
    {
        public GameOptions Options = new(false, true, true, false, false, false, false, false, true, false);
        public readonly List<GameOptions> Saved = new();
        public bool Boost, Overlay;
        public string? Game;
        public List<LibGame> Library = Enumerable.Range(1, 45).Select(i => new LibGame { Name = $"Jogo {i}", Store = "Steam", ExePath = $@"C:\j\{i}.exe" }).ToList();
        public LibGame? Selected;
        public List<GameTrendResult>? Trends = new();
        public List<DiagnosisEntry>? Sessions = new();
        public Func<string?> Html = () => null;
        public readonly List<string> Opened = new();

        public GamesViewModel Vm() => new(new GamesServices(
            () => Options, o => Saved.Add(o),
            () => Boost, () => { Boost = !Boost; return Task.CompletedTask; }, () => Game,
            () => Overlay, () => Overlay = !Overlay,
            _ => Library, g => Selected = g,
            () => Trends, () => Sessions, () => Html(), p => Opened.Add(p)));
    }

    [Fact]
    public void Carregar_opcoes_nao_salva_e_mudar_salva()
    {
        var f = new Fake();
        var vm = f.Vm();
        vm.LoadOptions();
        Assert.True(vm.Timer);
        Assert.Empty(f.Saved);
        vm.Quiet = true;
        Assert.Single(f.Saved);
        Assert.True(f.Saved[0].Quiet);
        Assert.True(f.Saved[0].Timer);
    }

    [Fact]
    public async Task Boost_e_overlay_mudam_textos()
    {
        var f = new Fake();
        var vm = f.Vm();
        vm.RefreshBoost();
        Assert.Equal("ATIVAR GAME BOOST", vm.BoostButtonText);
        Assert.StartsWith("Desligado", vm.ActiveGameText);
        await vm.ToggleBoostCommand.ExecuteAsync(null);
        Assert.True(vm.BoostOn);
        Assert.Equal("ATIVO", vm.BoostStateText);
        f.Game = "CS2";
        vm.RefreshBoost();
        Assert.Equal("Jogo ativo agora: CS2 · regras aplicadas", vm.ActiveGameText);
        vm.ToggleOverlayCommand.Execute(null);
        Assert.Equal("Desligar Overlay", vm.OverlayButtonText);
    }

    [Fact]
    public async Task Biblioteca_mostra_ate_40_e_jogar_seleciona()
    {
        var f = new Fake();
        var vm = f.Vm();
        bool scrolled = false;
        vm.GameSelected += () => scrolled = true;
        await vm.LoadLibraryAsync();
        Assert.Equal("45 jogo(s) encontrado(s) no PC", vm.LibraryText);
        Assert.Equal(40, vm.Games.Count);
        Assert.Equal("1.exe", vm.Games[0].File);
        vm.Games[2].PlayCommand.Execute(null);
        Assert.Equal("Jogo 3", f.Selected!.Name);
        Assert.True(scrolled);
    }

    [Fact]
    public void Historico_vazio_e_com_sessoes()
    {
        var f = new Fake();
        var vm = f.Vm();
        vm.RefreshIntel();
        Assert.True(vm.NoTrends);
        Assert.True(vm.NoSessions);

        f.Sessions!.Add(new DiagnosisEntry { GameName = "CS2", At = DateTime.UtcNow, Minutes = 30, Headline = "Ok", Recommendations = ["a", "b", "c", "d"] });
        vm.RefreshIntel();
        Assert.False(vm.NoSessions);
        Assert.Equal("→ a\n→ b\n→ c", vm.Sessions[0].Recommendations);
    }

    [Fact]
    public void Inteligencia_desligada_nao_mexe_na_aba()
    {
        var f = new Fake { Trends = null, Sessions = null };
        var vm = f.Vm();
        vm.RefreshIntel();
        Assert.False(vm.NoTrends);
        Assert.Empty(vm.Sessions);
    }

    [Fact]
    public void Relatorio_html()
    {
        var f = new Fake();
        var vm = f.Vm();
        Assert.False(vm.ShowIntelHtml);
        vm.ExportIntelHtmlCommand.Execute(null);
        Assert.StartsWith("Nenhuma sessão analisada", vm.IntelHtmlText);
        Assert.True(vm.ShowIntelHtml);

        f.Html = () => @"C:\r.html";
        vm.ExportIntelHtmlCommand.Execute(null);
        Assert.Equal(new[] { @"C:\r.html" }, f.Opened);

        f.Html = () => throw new IOException("disco cheio");
        vm.ExportIntelHtmlCommand.Execute(null);
        Assert.Equal("Não consegui salvar: disco cheio", vm.IntelHtmlText);
    }
}
