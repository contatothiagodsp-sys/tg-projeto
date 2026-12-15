using System.Diagnostics;
using ThgOptimization.Infrastructure;
using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>L-056 / A-056: prazo da auditoria, resultado parcial, cancelamento e limite de coletas em segundo plano.</summary>
public class AuditBudgetTests
{
    private static GamerCheck Check(string id, CheckLevel level = CheckLevel.Ok) => new()
    {
        Id = id, Title = "T " + id, Found = "achado " + id, Advice = "nada", Level = level, Weight = 0,
    };

    [Fact]
    public async Task L056_prazo_libera_tela_marca_incompleta_e_impede_orfas_crescentes()
    {
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        int calls = 0;
        var toasts = new List<string>();
        var vm = new AuditViewModel(
            new AuditServices(
                () =>
                {
                    int call = Interlocked.Increment(ref calls);
                    if (call == 1)
                    {
                        entered.Set();
                        release.Wait(TimeSpan.FromSeconds(5));
                        return [Check("tarde")];
                    }
                    return [Check("nova")];
                },
                new AppSettings(), () => { }, (_, _, _, _) => Task.FromResult(true), (t, m) => toasts.Add(t + ": " + m),
                Budget: TimeSpan.FromMilliseconds(150)),
            "TURBO", "Auditoria TURBO", "Auditando…", security: false, canFix: true);

        var sw = Stopwatch.StartNew();
        var first = vm.Run();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)), "a coleta lenta deveria ter começado");
        await first.WaitAsync(TimeSpan.FromSeconds(2));
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"a tela deveria ser liberada no prazo; levou {sw.Elapsed.TotalMilliseconds:0} ms");
        Assert.False(vm.Running);
        Assert.True(vm.IsIncomplete);
        Assert.Contains("incompleta", vm.Score, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(vm.Rows);

        // Enquanto a coleta antiga não termina, novas tentativas não criam tarefas órfãs.
        await vm.Run();
        await vm.Run();
        Assert.Equal(1, Volatile.Read(ref calls));

        // O retorno tardio da geração anterior é ignorado.
        release.Set();
        await Task.Delay(200);
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Empty(vm.Rows);
        Assert.True(vm.IsIncomplete);

        // Depois que a coleta antiga termina, uma nova auditoria roda normalmente.
        await vm.Run();
        Assert.Equal(2, Volatile.Read(ref calls));
        Assert.False(vm.IsIncomplete);
        Assert.Equal(new[] { "nova" }, vm.Rows.Select(r => r.Check.Id));
        Assert.StartsWith("Nota TURBO: ", vm.Score);
    }

    [Fact]
    public async Task L056_cancelamento_propaga_e_resultado_parcial_e_marcado_incompleto()
    {
        using var entered = new ManualResetEventSlim(false);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new AuditViewModel(
            new AuditServices(
                () => throw new InvalidOperationException("deveria usar a coleta cancelável"),
                new AppSettings(), () => { }, (_, _, _, _) => Task.FromResult(true), (_, _) => { },
                RunCancellable: token =>
                {
                    entered.Set();
                    using var reg = token.Register(() => canceled.TrySetResult());
                    try { Task.Delay(Timeout.Infinite, token).GetAwaiter().GetResult(); }
                    catch (OperationCanceledException) { }
                    return [Check("parcial", CheckLevel.Warn)];
                },
                Budget: TimeSpan.FromMilliseconds(150)),
            "TURBO", "Auditoria TURBO", "Auditando…", security: false, canFix: true);

        var task = vm.Run();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)), "a coleta cancelável deveria ter começado");
        await task.WaitAsync(TimeSpan.FromSeconds(2));
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(vm.Running);
        Assert.True(vm.IsIncomplete);
        Assert.Equal(new[] { "parcial" }, vm.Rows.Select(r => r.Check.Id));
        Assert.Contains("incompleta", vm.Score, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void L056_gameraudit_com_orcamento_esgotado_retorna_incompleto_sem_coletar()
    {
        using var scope = Wmi.UseBudget(TimeSpan.Zero);
        var checks = GamerAudit.Run(new GamerAudit.Context());
        var marker = Assert.Single(checks);
        Assert.Equal("audit.incomplete", marker.Id);
        Assert.Equal(CheckLevel.Info, marker.Level);
        Assert.Equal(0, marker.Weight);
    }

    [Fact]
    public void L056_gameraudit_com_cancelamento_retorna_incompleto_sem_coletar()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var scope = Wmi.UseBudget(TimeSpan.FromSeconds(5), cts.Token);
        var checks = GamerAudit.Run(new GamerAudit.Context());
        Assert.NotEmpty(checks);
        Assert.All(checks, c => Assert.Equal("audit.incomplete", c.Id));
    }

    [Fact]
    public async Task L056_orcamento_wmi_decresce_e_cancelamento_fica_disponivel()
    {
        using var cts = new CancellationTokenSource();
        using (Wmi.UseBudget(TimeSpan.FromMilliseconds(100), cts.Token))
        {
            Assert.Equal(cts.Token, Wmi.CurrentCancellationToken);
            Assert.NotNull(Wmi.RemainingBudget);
            Assert.False(Wmi.BudgetExpired);
            await Task.Delay(180);
            Assert.True(Wmi.BudgetExpired);
        }
        Assert.Null(Wmi.RemainingBudget);
        Assert.False(Wmi.BudgetExpired);
    }
}
