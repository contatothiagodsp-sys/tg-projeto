using ThgOptimization.Core.Performance;
using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Lista de ajustes do Otimizar sem tocar no Windows: ajustes falsos e um "salvar" que só conta.</summary>
public class TweaksViewModelTests
{
    private sealed class Fake
    {
        public readonly Dictionary<string, bool> On = new();
        public int Saves;
        public bool ConfirmAnswer = true;
        public readonly List<string> Toasts = new();

        public Tweak Make(string id, bool on, TweakSafety safety = TweakSafety.Safe, TweakImpact impact = TweakImpact.Medium, bool restart = false)
        {
            On[id] = on;
            return new Tweak
            {
                Id = id, Title = "T " + id, Description = "desc " + id, Effect = id == "b" ? "efeito especial" : "",
                Safety = safety, Impact = impact, NeedsRestart = restart,
                Read = () => On[id],
                Write = (v, _) => On[id] = v,
                Restore = _ => On[id] = false,
            };
        }

        public TweaksViewModel Vm(params Tweak[] tweaks) => new(new TweaksServices(
            () => tweaks, new AppSettings(), () => Saves++,
            (_, _, _, _) => Task.FromResult(ConfirmAnswer), (t, m) => Toasts.Add(t + ": " + m),
            () => TweakEligibilityContext.Create("AMD Ryzen 5 5600", isLaptop: false, isHybridCpu: false, isDualCcdX3d: false)));
    }

    [Fact]
    public async Task Filtros_e_busca_usam_o_estado_lido()
    {
        var f = new Fake();
        var vm = f.Vm(f.Make("a", true), f.Make("b", false), f.Make("c", false, TweakSafety.Advanced), f.Make("d", false, impact: TweakImpact.Situational));
        Assert.StartsWith("Lendo", vm.Summary);
        await vm.RefreshAsync();
        Assert.Equal(2, vm.VisibleCount); // rec: a, b
        vm.Filter = "on";
        Assert.Equal(new[] { "a" }, vm.Visible.Select(r => r.Tweak.Id));
        vm.Filter = "adv";
        Assert.Equal(new[] { "c", "d" }, vm.Visible.Select(r => r.Tweak.Id));
        vm.Filter = "all";
        vm.Search = "ESPECIAL";
        Assert.Equal(new[] { "b" }, vm.Visible.Select(r => r.Tweak.Id));
        vm.Search = "nada";
        Assert.True(vm.IsEmpty);
        Assert.StartsWith("1 ativo(s) de 4 · 1 recomendado", vm.Summary);
    }

    [Fact]
    public async Task Interruptor_aplica_desfaz_e_salva()
    {
        var f = new Fake();
        var vm = f.Vm(f.Make("a", false));
        await vm.RefreshAsync();
        var row = vm.Visible.Single();
        Assert.False(row.IsOn);
        await vm.ToggleAsync(row, true);
        Assert.True(f.On["a"]);
        Assert.True(row.IsOn);
        Assert.Equal(true, row.State);
        await vm.ToggleAsync(row, false);
        Assert.False(f.On["a"]);
        Assert.Equal(2, f.Saves);
    }

    [Fact]
    public async Task Aplicar_recomendados_pula_reinicio_avancado_e_cancelamento()
    {
        var f = new Fake();
        var vm = f.Vm(f.Make("a", false), f.Make("r", false, restart: true), f.Make("x", false, TweakSafety.Advanced));
        f.ConfirmAnswer = false;
        await vm.ApplyRecommendedCommand.ExecuteAsync(null);
        Assert.False(f.On["a"]);
        Assert.Equal(0, f.Saves);

        f.ConfirmAnswer = true;
        await vm.ApplyRecommendedCommand.ExecuteAsync(null);
        Assert.True(f.On["a"]);
        Assert.False(f.On["r"]);
        Assert.False(f.On["x"]);
        Assert.Contains(f.Toasts, t => t.Contains("1 melhoria"));
        Assert.False(vm.Working);

        await vm.ApplyRecommendedCommand.ExecuteAsync(null);
        Assert.Contains(f.Toasts, t => t.Contains("já estão aplicados"));
    }

    [Fact]
    public async Task Restaurar_desfaz_so_o_que_esta_ligado()
    {
        var f = new Fake();
        var vm = f.Vm(f.Make("a", true), f.Make("b", false));
        await vm.RestoreAllCommand.ExecuteAsync(null);
        Assert.False(f.On["a"]);
        Assert.Equal(1, f.Saves);
        Assert.Contains(f.Toasts, t => t.StartsWith("Ajustes restaurados"));
        await vm.RefreshAsync();
        Assert.All(vm.Visible, r => Assert.False(r.IsOn));
    }
}
