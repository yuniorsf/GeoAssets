namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>Bounded polling for asynchronous outcomes (the broker, the trace backend): no fixed sleeps, a deadline instead.</summary>
internal static class Poll
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Calls <paramref name="probe"/> until it returns a value, at most for <paramref name="timeout"/>; then throws a
    /// <see cref="TimeoutException"/> naming <paramref name="what"/> and the last observation <paramref name="describe"/> gives.
    /// </summary>
    public static async Task<T> UntilAsync<T>(
        string what, TimeSpan timeout, Func<CancellationToken, Task<T?>> probe, Func<string>? describe, CancellationToken ct)
        where T : class
    {
        var clock = TimeProvider.System;
        var started = clock.GetTimestamp();
        while (true)
        {
            if (await probe(ct) is { } value) return value;

            if (clock.GetElapsedTime(started) >= timeout)
                throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0}s waiting for {what}. Last seen: {describe?.Invoke() ?? "(nothing)"}");

            await Task.Delay(Interval, clock, ct);
        }
    }
}
