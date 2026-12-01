using System.Threading.Channels;
using GeoAssets.Provider.PostgreSQL.Repositories;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// A scripted <see cref="IFeatureWriteFeed"/> (XD01-508): each <see cref="ListenAsync"/> is refused while
/// <see cref="RefuseSubscriptions"/> lasts (as a database that is down would), otherwise subscribes and hands on every
/// <see cref="Deliver"/>ed announcement until it is cancelled, a callback fails, or <see cref="Drop"/> ends it.
/// </summary>
internal sealed class FakeFeatureWriteFeed : IFeatureWriteFeed
{
    private readonly Channel<object> _events = Channel.CreateUnbounded<object>();
    private readonly Channel<bool> _subscribed = Channel.CreateUnbounded<bool>();
    private readonly Channel<bool> _handled = Channel.CreateUnbounded<bool>();
    private int _subscriptions;
    private int _refusals;

    /// <summary>Subscriptions refused before one succeeds.</summary>
    public int RefuseSubscriptions
    {
        get => Volatile.Read(ref _refusals);
        set => Volatile.Write(ref _refusals, value);
    }

    public int Subscriptions => Volatile.Read(ref _subscriptions);

    /// <summary>Whether the last subscription saw its token cancelled.</summary>
    public bool Cancelled { get; private set; }

    public void Deliver(FeatureWriteAnnouncement announcement) => _events.Writer.TryWrite(announcement);

    public void Drop() => _events.Writer.TryWrite(new InvalidOperationException("The connection was lost."));

    /// <summary>The next successful subscription (its <c>subscribed</c> callback returned), within 10 s.</summary>
    public Task<bool> WaitSubscribedAsync() => SignalledAsync(_subscribed);

    /// <summary>The next delivered announcement its <c>written</c> callback handled without failing, within 10 s.</summary>
    public Task<bool> WaitHandledAsync() => SignalledAsync(_handled);

    public async Task ListenAsync(
        Func<CancellationToken, Task> subscribed, Func<FeatureWriteAnnouncement, CancellationToken, Task> written, CancellationToken ct)
    {
        Interlocked.Increment(ref _subscriptions);
        if (Interlocked.Decrement(ref _refusals) >= 0) throw new InvalidOperationException("The database is down.");

        Interlocked.Increment(ref _refusals);
        try
        {
            await subscribed(ct);
            _subscribed.Writer.TryWrite(true);
            await foreach (var item in _events.Reader.ReadAllAsync(ct))
            {
                if (item is Exception lost) throw lost;

                await written((FeatureWriteAnnouncement)item, ct);
                _handled.Writer.TryWrite(true);
            }
        }
        finally
        {
            Cancelled = ct.IsCancellationRequested;
        }
    }

    private static async Task<bool> SignalledAsync(Channel<bool> signal)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            return await signal.Reader.ReadAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
