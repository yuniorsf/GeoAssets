using System.Collections.Concurrent;
using Microsoft.Extensions.Time.Testing;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// A <see cref="FakeTimeProvider"/> that also records the due time of every timer asked of it — the delays
/// <see cref="Task.Delay(TimeSpan, TimeProvider, CancellationToken)"/> waits — so a test reads each backoff exactly and
/// advances time only once that timer exists.
/// </summary>
internal sealed class RecordingTimeProvider : TimeProvider
{
    private readonly FakeTimeProvider _time = new();
    private readonly ConcurrentQueue<TimeSpan> _delays = new();

    public IReadOnlyList<TimeSpan> Delays => [.. _delays];

    public override DateTimeOffset GetUtcNow() => _time.GetUtcNow();

    public override long GetTimestamp() => _time.GetTimestamp();

    public override long TimestampFrequency => _time.TimestampFrequency;

    public override TimeZoneInfo LocalTimeZone => _time.LocalTimeZone;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = _time.CreateTimer(callback, state, dueTime, period);
        _delays.Enqueue(dueTime);
        return timer;
    }

    public void Advance(TimeSpan delta) => _time.Advance(delta);

    /// <summary>Waits until <paramref name="count"/> timers have been asked for (within 10 s).</summary>
    public async Task WaitForDelaysAsync(int count)
    {
        for (var i = 0; i < 1_000 && _delays.Count < count; i++)
            await Task.Delay(10);

        if (_delays.Count < count)
            throw new TimeoutException($"Only {_delays.Count} of {count} delays were asked for.");
    }
}
