using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>TURBO e SHIELD sem tocar no Windows: verificações falsas e um "salvar" que só conta.</summary>
public class AuditViewModelTests
{
    private sealed class Fake
    {
        public readonly HashSet<string> Fixed = new();
        public int Saves;
        public bool Confirm = true;
        public readonly List<string> Toasts = new();

        public GamerCheck Check(string id, CheckLevel level, bool autoFix = false, string fail = "") => new()
        {
            Id = id, Title = "T " + id, Found = "achado " + id, Advice = "faça " + id, Level = level,
            Fix = autoFix ? FixKind.Auto : FixKind.None,
            AutoFix = autoFix ? _ => { Fixed.Add(id); return fail; } : null,
        };

        public AuditViewModel Vm(Func<List<GamerCheck>> run, bool canFix = true) => new(
            new AuditServices(run, new AppSettings(), () => Saves++, (_, _, _, _) => Task.FromResult(Confirm), (t, m) => Toasts.Add(t + ": " + m)),
            "TURBO", "Auditoria TURBO", "Auditando…", security: false, canFix);
    }

    [Fact]
    public async Task Nota_ordem_e_filtro_de_pendencias()
    {
        var f = new Fake();
        var vm = f.Vm(() => [f.Check("ok", CheckLevel.Ok), f.Check("warn", CheckLevel.Warn), f.Check("bad", CheckLevel.Bad)]);
        Assert.Equal("Auditoria TURBO", vm.Score);
        await vm.Run();
        Assert.StartsWith("Nota TURBO: ", vm.Score);
        Assert.Contains("2 pendência", vm.Score);
        Assert.Equal(new[] { "bad", "warn" }, vm.Rows.Select(r => r.Check.Id));
        vm.ShowIssuesCommand.Execute("all");
        Assert.Equal(new[] { "bad", "warn", "ok" }, vm.Rows.Select(r => r.Check.Id));
        Assert.Equal("Crítico", vm.Rows[0].LevelLabel);
        Assert.True(vm.Rows[0].IsBad);
        Assert.Equal("achado bad — faça bad", vm.Rows[0].Text);
    }

    [Fact]
    public async Task Sem_pendencias_o_filtro_mostra_tudo()
    {
        var f = new Fake();
        var vm = f.Vm(() => [f.Check("a", CheckLevel.Ok), f.Check("b", CheckLevel.Info)]);
        await vm.Run();
        Assert.Equal(2, vm.Rows.Count);
    }

    [Fact]
    public async Task Corrigir_um_item_salva_e_mostra_erro()
    {
        var f = new Fake();
        var vm = f.Vm(() => [f.Check("x", CheckLevel.Warn, autoFix: true), f.Check("y", CheckLevel.Bad, autoFix: true, fail: "negado")]);
        await vm.Run();
        var x = vm.Rows.Single(r => r.Check.Id == "x");
        var y = vm.Rows.Single(r => r.Check.Id == "y");
        Assert.True(x.HasFix);
        await x.FixCommand.ExecuteAsync(null);
        Assert.Equal("Aplicado", x.FixText);
        Assert.False(x.FixEnabled);
        await y.FixCommand.ExecuteAsync(null);
        Assert.Equal("Erro", y.FixText);
        Assert.Contains(f.Toasts, t => t == "T y: negado");
        Assert.Equal(2, f.Saves);
    }

    [Fact]
    public async Task Aplicar_seguros_pede_confirmacao_e_roda_de_novo()
    {
        var f = new Fake();
        int runs = 0;
        var vm = f.Vm(() => { runs++; return [f.Check("x", CheckLevel.Warn, autoFix: true), f.Check("info", CheckLevel.Ok, autoFix: true)]; });
        await vm.FixAllCommand.ExecuteAsync(null); // sem auditoria ainda: nada
        Assert.Empty(f.Fixed);
        await vm.Run();
        f.Confirm = false;
        await vm.FixAllCommand.ExecuteAsync(null);
        Assert.Empty(f.Fixed);
        f.Confirm = true;
        await vm.FixAllCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "x" }, f.Fixed);
        Assert.Contains(f.Toasts, t => t == "TURBO: 1 de 1 correções aplicadas.");
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task Sem_correcao_quando_a_pagina_nao_permite()
    {
        var f = new Fake();
        var vm = f.Vm(() => [f.Check("x", CheckLevel.Warn, autoFix: true)], canFix: false);
        await vm.Run();
        Assert.False(vm.Rows.Single().HasFix);
    }

    [Fact]
    public async Task Falha_da_auditoria_aparece_na_nota()
    {
        var f = new Fake();
        var vm = f.Vm(() => throw new InvalidOperationException("sem WMI"));
        await vm.Run();
        Assert.StartsWith("Não deu para auditar", vm.Score);
        Assert.False(vm.Running);
    }
}
