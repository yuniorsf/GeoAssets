namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>
/// Convergence over a live broker: a condition probed every <see cref="PollInterval"/> until it holds or a bounded timeout
/// elapses (measured on a <see cref="TimeProvider"/>) — never a fixed sleep standing in for "the message has arrived".
/// </summary>
public static class Eventually
{
    /// <summary>How long a live-broker assertion waits by default: generous for a loaded machine, finite for a broken one.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The pause between two probes.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>Probes <paramref name="condition"/> until it returns true; throws <see cref="TimeoutException"/> naming <paramref name="what"/> otherwise.</summary>
    public static async Task UntilAsync(
        Func<Task<bool>> condition, string what, TimeSpan? timeout = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentException.ThrowIfNullOrWhiteSpace(what);

        var clock = timeProvider ?? TimeProvider.System;
        var limit = timeout ?? DefaultTimeout;
        var started = clock.GetTimestamp();
        while (true)
        {
            if (await condition()) return;
            if (clock.GetElapsedTime(started) >= limit)
                throw new TimeoutException($"Not reached within {limit.TotalSeconds:0.#} s: {what}.");
            await Task.Delay(PollInterval, clock);
        }
    }

    /// <summary>Probes a synchronous <paramref name="condition"/> until it returns true (see the asynchronous overload).</summary>
    public static Task UntilAsync(Func<bool> condition, string what, TimeSpan? timeout = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return UntilAsync(() => Task.FromResult(condition()), what, timeout, timeProvider);
    }
}
