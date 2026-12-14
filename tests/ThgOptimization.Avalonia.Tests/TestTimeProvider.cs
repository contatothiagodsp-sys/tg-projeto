namespace ThgOptimization.Avalonia.Tests;

internal sealed class TestTimeProvider : TimeProvider
{
    private readonly object _lock = new();
    private readonly List<TestTimer> _timers = new();
    private DateTimeOffset _utcNow;
    private long _timestamp;

    public TestTimeProvider(DateTimeOffset? start = null)
    {
        _utcNow = start ?? new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        _timestamp = 1_000_000;
    }

    public override DateTimeOffset GetUtcNow() { lock (_lock) return _utcNow; }
    public override long GetTimestamp() { lock (_lock) return _timestamp; }
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new TestTimer(this, callback, state, dueTime, period);
        lock (_lock) _timers.Add(timer);
        return timer;
    }

    public void Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(delta));
        DateTimeOffset target;
        lock (_lock) target = _utcNow + delta;

        while (true)
        {
            TestTimer? next = null;
            DateTimeOffset fireAt = DateTimeOffset.MaxValue;
            lock (_lock)
            {
                foreach (var t in _timers)
                {
                    if (!t.Disposed && t.NextFireAt is DateTimeOffset at && at <= target && at < fireAt)
                    {
                        fireAt = at;
                        next = t;
                    }
                }
                if (next == null)
                {
                    _timestamp += (target - _utcNow).Ticks;
                    _utcNow = target;
                    break;
                }
                _timestamp += (fireAt - _utcNow).Ticks;
                _utcNow = fireAt;
                next.ScheduleNextAfterFire(fireAt);
            }
            next.Invoke();
        }
    }

    private sealed class TestTimer : ITimer
    {
        private readonly TestTimeProvider _owner;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private TimeSpan _period;
        public DateTimeOffset? NextFireAt { get; private set; }
        public bool Disposed { get; private set; }

        public TestTimer(TestTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
            _period = period;
            NextFireAt = dueTime == Timeout.InfiniteTimeSpan ? null : owner.GetUtcNow() + dueTime;
        }

        public void ScheduleNextAfterFire(DateTimeOffset firedAt)
        {
            NextFireAt = _period == Timeout.InfiniteTimeSpan || _period <= TimeSpan.Zero ? null : firedAt + _period;
        }

        public void Invoke()
        {
            if (!Disposed) _callback(_state);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_owner._lock)
            {
                if (Disposed) return false;
                _period = period;
                NextFireAt = dueTime == Timeout.InfiniteTimeSpan ? null : _owner.GetUtcNow() + dueTime;
                return true;
            }
        }

        public void Dispose()
        {
            lock (_owner._lock)
            {
                Disposed = true;
                NextFireAt = null;
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
