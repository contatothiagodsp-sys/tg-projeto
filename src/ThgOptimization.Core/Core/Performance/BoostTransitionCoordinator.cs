namespace ThgOptimization.Core.Performance;

/// <summary>
/// Serializa as alternâncias do GAME BOOST: uma por vez, de onde vier (botão, bandeja, atalho ou Central). Duas
/// intenções iguais e simultâneas compartilham a mesma transição; uma intenção contrária espera a anterior terminar
/// (a última pedida vence). O trabalho real fica nas funções injetadas, para o teste usar um executor falso e nunca
/// tocar o PC de verdade.
/// </summary>
public sealed class BoostTransitionCoordinator
{
    private readonly Func<bool> _isActive;
    private readonly Func<Task> _applyAsync;
    private readonly Func<Task> _revertAsync;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();

    private bool _desired;
    private Task? _shared;
    private bool? _sharedTarget;

    public BoostTransitionCoordinator(Func<bool> isActive, Func<Task> applyAsync, Func<Task> revertAsync)
    {
        _isActive = isActive ?? throw new ArgumentNullException(nameof(isActive));
        _applyAsync = applyAsync ?? throw new ArgumentNullException(nameof(applyAsync));
        _revertAsync = revertAsync ?? throw new ArgumentNullException(nameof(revertAsync));
        _desired = isActive();
    }

    /// <summary>Alterna em relação ao estado atual. Igual a <see cref="SetEnabledAsync"/> com a intenção contrária.</summary>
    public Task ToggleAsync() => SetEnabledAsync(!_isActive());

    /// <summary>Leva o Boost para o estado pedido, sem disputar com outra transição em andamento.</summary>
    public Task SetEnabledAsync(bool enable)
    {
        lock (_sync)
        {
            _desired = enable;
            if (_shared is { } shared && _sharedTarget == enable)
                return shared;
        }
        return DriveAsync();
    }

    private async Task DriveAsync()
    {
        await _gate.WaitAsync();
        try
        {
            while (true)
            {
                bool enable;
                lock (_sync) enable = _desired;
                if (_isActive() == enable) return;
                var task = enable ? _applyAsync() : _revertAsync();
                lock (_sync) { _shared = task; _sharedTarget = enable; }
                try { await task; }
                finally { lock (_sync) { _shared = null; _sharedTarget = null; } }
            }
        }
        finally { _gate.Release(); }
    }
}
