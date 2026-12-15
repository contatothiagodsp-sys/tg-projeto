using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Central de Restauração com grupos falsos.</summary>
public class RecoveryViewModelTests
{
    private sealed class Fake
    {
        public readonly Dictionary<string, int> Counts = new() { ["Fans"] = 0, ["Ajustes"] = 3, ["Rede"] = 1 };
        public readonly List<string> Undone = new();
        public string? FailOn;
        public bool Confirm = true;
        public int After;
        public readonly List<string> Toasts = new();

        public RecoveryViewModel Vm() => new(new RecoveryServices(
            () => Counts.Select(kv => new RecoveryGroup(kv.Key, "d", kv.Value, "item(ns)", () =>
            {
                Undone.Add(kv.Key);
                if (kv.Key == FailOn) return Task.FromResult<IReadOnlyList<string>>(["hags"]);
                Counts[kv.Key] = 0;
                return Task.FromResult<IReadOnlyList<string>>([]);
            })).ToList(),
            (_, _, _, _) => Task.FromResult(Confirm),
            (t, m) => Toasts.Add(t + ": " + m),
            () => After++));
    }

    [Fact]
    public void Alterados_primeiro_e_contagem()
    {
        var f = new Fake();
        var vm = f.Vm();
        vm.Refresh();
        Assert.Equal(2, vm.Pending);
        Assert.Equal("2 grupo(s) com alterações do tHg.", vm.Status);
        Assert.Equal("Fans", vm.Rows[^1].Title);
        Assert.Equal("Original", vm.Rows[^1].Badge);
        Assert.False(vm.Rows[^1].CanUndo);
        Assert.Equal("3 item(ns)", vm.Rows[0].Badge);
        Assert.True(vm.CanUndoAll);
    }

    [Fact]
    public async Task Desfazer_um_grupo()
    {
        var f = new Fake();
        var vm = f.Vm();
        vm.Refresh();
        await vm.Rows.Single(r => r.Title == "Rede").UndoCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "Rede" }, f.Undone);
        Assert.Equal(1, vm.Pending);
        Assert.Equal(1, f.After);
        Assert.StartsWith("Pronto: 1 grupo(s)", vm.Status);
    }

    [Fact]
    public async Task Desfazer_tudo_pede_confirmacao_e_conta_o_que_nao_voltou()
    {
        var f = new Fake { Confirm = false };
        var vm = f.Vm();
        vm.Refresh();
        await vm.UndoAllCommand.ExecuteAsync(null);
        Assert.Empty(f.Undone);

        f.Confirm = true;
        f.FailOn = "Ajustes";
        await vm.UndoAllCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "Ajustes", "Rede" }, f.Undone);
        Assert.Contains("Ajustes: hags", vm.Status);
        Assert.Contains("pendência", vm.Status);
        Assert.Contains(f.Toasts, t => t.Contains("Parte não voltou"));
        Assert.Equal(1, vm.Pending);
        Assert.False(vm.Busy);
    }

    [Fact]
    public async Task L052_desfazer_tudo_lista_itens_de_inicializacao_antes_da_confirmacao()
    {
        string? body = null;
        bool undone = false;
        var vm = new RecoveryViewModel(new RecoveryServices(
            () => new List<RecoveryGroup>
            {
                new("Itens de inicialização", "Programas de inicialização alterados pelo tHg: Discord, Steam.",
                    2, "item(ns)", () =>
                    {
                        undone = true;
                        return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
                    }, UndoItems: new[] { "Discord", "Steam" }),
            },
            (_, b, _, _) => { body = b; return Task.FromResult(false); },
            (_, _) => { },
            () => { }));
        vm.Refresh();
        await vm.UndoAllCommand.ExecuteAsync(null);
        Assert.False(undone);
        Assert.NotNull(body);
        Assert.Contains("Discord", body);
        Assert.Contains("Steam", body);
        Assert.Contains("Itens de inicialização", body);
    }

    [Fact]
    public void Exibe_aviso_de_quarentena_quando_informado()
    {
        var vm = new RecoveryViewModel(new RecoveryServices(
            () => new(),
            (_, _, _, _) => Task.FromResult(false),
            (_, _) => { },
            () => { },
            () => "Cópia anterior movida para quarentena (nao-confiavel-1). Descartado: sec.*."));
        vm.Refresh();
        Assert.True(vm.HasQuarantineWarning);
        Assert.Contains("quarentena", vm.QuarantineWarning);
    }
}
