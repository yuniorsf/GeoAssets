namespace GeoAssets.Provider.PostgreSQL.Tests.TestDoubles;

/// <summary>
/// A <see cref="TimeProvider"/> whose timers fire only when <see cref="FireAll"/> is called, whatever their due time — so a
/// test decides when a client-side timeout elapses. <see cref="Created"/> counts the timers asked for.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];
    private readonly Lock _gate = new();

    public int Created
    {
        get
        {
            lock (_gate) return _timers.Count;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(callback, state);
        lock (_gate) _timers.Add(timer);
        return timer;
    }

    /// <summary>Fires every live timer once.</summary>
    public void FireAll()
    {
        ManualTimer[] timers;
        lock (_gate) timers = [.. _timers];
        foreach (var timer in timers) timer.Fire();
    }

    private sealed class ManualTimer(TimerCallback callback, object? state) : ITimer
    {
        private volatile bool _disposed;

        public void Fire()
        {
            if (!_disposed) callback(state);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => !_disposed;

        public void Dispose() => _disposed = true;

        public ValueTask DisposeAsync()
        {
            _disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
