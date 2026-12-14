namespace ThgOptimization.Core.Oc;

/// <summary>Estado anterior guardado para desfazer um ajuste de energia/teto da GPU caso não seja confirmado.</summary>
public sealed record OcPendingAdjustment(uint PreviousPowerMw, uint? PreviousCapMhz);

/// <summary>
/// Sessão de confirmação com prazo próprio via <see cref="TimeProvider"/>, independente do OnTick da página.
/// Confirmar, expirar, reverter manualmente e encerrar são serializados para garantir no máximo uma reversão
/// bem-sucedida e preservar a pendência quando a reversão falhar.
/// </summary>
public sealed class OcConfirmationSession : IDisposable
{
    private readonly TimeProvider _time;
    private readonly Func<OcPendingAdjustment, Task<bool>> _revertAsync;
    private readonly Action<int> _onCountdown;
    private readonly Action? _onExpiredStarting;
    private readonly Action? _onPendingChanged;
    private readonly SemaphoreSlim _opGate = new(1, 1);
    private readonly object _sync = new();

    private OcPendingAdjustment? _pending;
    private DateTimeOffset _deadline;
    private ITimer? _timer;
    private Task _inflightRevert = Task.CompletedTask;
    private bool _disposed;

    public OcConfirmationSession(
        TimeProvider time,
        Func<OcPendingAdjustment, Task<bool>> revertAsync,
        Action<int> onCountdown,
        Action? onExpiredStarting = null,
        Action? onPendingChanged = null)
    {
        _time = time ?? TimeProvider.System;
        _revertAsync = revertAsync ?? throw new ArgumentNullException(nameof(revertAsync));
        _onCountdown = onCountdown ?? throw new ArgumentNullException(nameof(onCountdown));
        _onExpiredStarting = onExpiredStarting;
        _onPendingChanged = onPendingChanged;
    }

    public bool HasPending
    {
        get { lock (_sync) return _pending != null; }
    }

    public OcPendingAdjustment? Pending
    {
        get { lock (_sync) return _pending; }
    }

    /// <summary>Tarefa da reversão disparada pelo estouro do prazo (para testes aguardarem sem polling cego).</summary>
    public Task PendingRevertTask
    {
        get { lock (_sync) return _inflightRevert; }
    }

    public void Arm(uint previousPowerMw, uint? previousCapMhz, TimeSpan timeout)
    {
        int seconds = Math.Max(1, (int)Math.Ceiling(timeout.TotalSeconds));
        lock (_sync)
        {
            if (_disposed) return;
            _timer?.Dispose();
            _pending = new OcPendingAdjustment(previousPowerMw, previousCapMhz);
            _deadline = _time.GetUtcNow() + timeout;
            _timer = _time.CreateTimer(OnTimerTick, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
        _onCountdown(seconds);
        _onPendingChanged?.Invoke();
    }

    private void OnTimerTick(object? _)
    {
        int left;
        lock (_sync)
        {
            if (_disposed || _pending == null || _timer == null) return;
            left = (int)Math.Ceiling((_deadline - _time.GetUtcNow()).TotalSeconds);
            if (left <= 0)
            {
                _timer.Dispose();
                _timer = null;
                _inflightRevert = Task.Run(() => RevertCoreAsync(fromExpiry: true));
            }
        }
        if (left > 0)
        {
            _onCountdown(left);
        }
        else
        {
            _onCountdown(0);
        }
    }

    public bool Confirm()
    {
        _opGate.Wait();
        try
        {
            lock (_sync)
            {
                if (_pending == null) return false;
                _pending = null;
                _timer?.Dispose();
                _timer = null;
            }
            _onCountdown(0);
            _onPendingChanged?.Invoke();
            return true;
        }
        finally
        {
            _opGate.Release();
        }
    }

    public void Clear()
    {
        _opGate.Wait();
        try
        {
            bool changed;
            lock (_sync)
            {
                changed = _pending != null;
                _pending = null;
                _timer?.Dispose();
                _timer = null;
            }
            _onCountdown(0);
            if (changed) _onPendingChanged?.Invoke();
        }
        finally
        {
            _opGate.Release();
        }
    }

    public Task<bool> RevertAsync() => RevertCoreAsync(fromExpiry: false);

    private async Task<bool> RevertCoreAsync(bool fromExpiry)
    {
        await _opGate.WaitAsync().ConfigureAwait(false);
        try
        {
            OcPendingAdjustment? pending;
            lock (_sync)
            {
                pending = _pending;
                if (pending == null) return false;
                _timer?.Dispose();
                _timer = null;
            }
            _onCountdown(0);
            if (fromExpiry) _onExpiredStarting?.Invoke();

            bool confirmed = await _revertAsync(pending).ConfigureAwait(false);
            if (confirmed)
            {
                lock (_sync) _pending = null;
                _onPendingChanged?.Invoke();
            }
            return confirmed;
        }
        finally
        {
            _opGate.Release();
        }
    }

    public void Dispose()
    {
        _opGate.Wait();
        try
        {
            OcPendingAdjustment? pending;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _timer?.Dispose();
                _timer = null;
                pending = _pending;
            }
            _onCountdown(0);
            if (pending != null)
            {
                bool confirmed = _revertAsync(pending).GetAwaiter().GetResult();
                if (confirmed)
                {
                    lock (_sync) _pending = null;
                    _onPendingChanged?.Invoke();
                }
            }
        }
        finally
        {
            _opGate.Release();
        }
    }
}
