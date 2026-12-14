using ThgOptimization.Core.Performance;

namespace ThgOptimization.Tests;

/// <summary>
/// L-045 (A-045): várias entradas (botão, bandeja, atalho, Central) podem alternar o Boost ao mesmo tempo. O
/// coordenador exige uma aplicação e no máximo uma reversão, usando executor falso — nada toca o PC de verdade.
/// </summary>
public class BoostTransitionCoordinatorTests
{
    [Fact]
    public async Task Toggle_simultaneo_de_botao_e_bandeja_aplica_uma_vez_e_desligar_reverte_uma_vez()
    {
        bool active = false;
        int applies = 0, reverts = 0;
        var block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var coord = new BoostTransitionCoordinator(
            isActive: () => active,
            applyAsync: () =>
            {
                applies++;
                return WaitThenAsync(block, () => active = true);
            },
            revertAsync: () =>
            {
                reverts++;
                active = false;
                return Task.CompletedTask;
            });

        var button = coord.ToggleAsync();               // botão: desligado -> ligado
        var tray = coord.ToggleAsync();                 // bandeja no mesmo instante: ainda desligado -> ligado
        var exit = coord.SetEnabledAsync(false);        // saída/Central: desliga

        // As três intenções chegam ao coordenador com o executor ainda bloqueado.
        await Task.Delay(50);
        Assert.Equal(1, applies);
        Assert.Equal(0, reverts);

        block.SetResult();
        await Task.WhenAll(button, tray, exit);

        Assert.Equal(1, applies);                       // uma única preparação
        Assert.Equal(1, reverts);                       // no máximo uma reversão
        Assert.False(active);
    }

    [Fact]
    public async Task Toggle_simultaneo_sem_desligar_aplica_uma_vez_e_fica_ligado()
    {
        bool active = false;
        int applies = 0, reverts = 0;
        var block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var coord = new BoostTransitionCoordinator(
            isActive: () => active,
            applyAsync: () =>
            {
                applies++;
                return WaitThenAsync(block, () => active = true);
            },
            revertAsync: () =>
            {
                reverts++;
                active = false;
                return Task.CompletedTask;
            });

        var button = coord.ToggleAsync();
        var tray = coord.ToggleAsync();

        await Task.Delay(50);
        Assert.Equal(1, applies);

        block.SetResult();
        await Task.WhenAll(button, tray);

        Assert.Equal(1, applies);
        Assert.Equal(0, reverts);
        Assert.True(active);
    }

    [Fact]
    public async Task Intencao_contraria_espera_a_anterior_e_a_ultima_pedida_vence()
    {
        bool active = false;
        int applies = 0, reverts = 0;
        var block = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var coord = new BoostTransitionCoordinator(
            isActive: () => active,
            applyAsync: () =>
            {
                applies++;
                return WaitThenAsync(block, () => active = true);
            },
            revertAsync: () =>
            {
                reverts++;
                active = false;
                return Task.CompletedTask;
            });

        var liga = coord.SetEnabledAsync(true);
        var desliga = coord.SetEnabledAsync(false);     // intenção contrária, chega com o apply em andamento

        await Task.Delay(50);
        Assert.Equal(1, applies);
        Assert.Equal(0, reverts);

        block.SetResult();
        await Task.WhenAll(liga, desliga);

        Assert.Equal(1, applies);                       // aplica uma vez
        Assert.Equal(1, reverts);                       // depois reverte (última pedida = desligar)
        Assert.False(active);
    }

    [Fact]
    public async Task SetEnabledAsync_para_o_estado_atual_nao_executa_nada()
    {
        bool active = false;
        int applies = 0, reverts = 0;

        var coord = new BoostTransitionCoordinator(
            isActive: () => active,
            applyAsync: () => { applies++; active = true; return Task.CompletedTask; },
            revertAsync: () => { reverts++; active = false; return Task.CompletedTask; });

        await coord.SetEnabledAsync(false);             // já desligado: não faz nada

        Assert.Equal(0, applies);
        Assert.Equal(0, reverts);
        Assert.False(active);
    }

    private static async Task WaitThenAsync(TaskCompletionSource block, Action after)
    {
        await block.Task;
        after();
    }
}
