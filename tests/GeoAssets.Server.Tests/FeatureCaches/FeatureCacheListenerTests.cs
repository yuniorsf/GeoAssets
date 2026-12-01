using FluentAssertions;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Server.Modules.PostgresSpatial;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// XD01-508 — <see cref="FeatureCacheListener"/> over a <see cref="FakeFeatureWriteFeed"/> and a
/// <see cref="RecordingTimeProvider"/>: each subscription reconciles the caches, each announcement is applied; a lost or
/// refused subscription — or one a failed re-read ended — is counted and retried after
/// <see cref="FeatureCacheSyncOptions.ReconnectDelay"/>, doubling up to <see cref="FeatureCacheSyncOptions.MaxReconnectDelay"/>,
/// back to the first delay once a subscription succeeds; stopping the host ends the loop, listening or backing off.
/// </summary>
[Collection(FeatureCacheCollection.Name)]
public sealed class FeatureCacheListenerTests
{
    private const string Own = "replica-own";
    private static readonly Guid Org = Guid.Parse("0a0b0c0d-0000-4000-8000-000000000508");
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    private static readonly FeatureCacheSyncOptions Options = new()
    {
        ReconnectDelay = OneSecond,
        MaxReconnectDelay = TimeSpan.FromSeconds(4),
    };

    [Fact]
    public async Task ASubscription_ReconcilesTheCaches_AndItsAnnouncementsAreApplied()
    {
        var (listener, feed, caches, _) = Create();
        using var stopping = listener;

        await listener.StartAsync(CancellationToken.None);
        (await feed.WaitSubscribedAsync()).Should().BeTrue();
        feed.Deliver(FeatureWriteAnnouncement.ForFeatures("replica-peer", Org, ["f-1"]));
        feed.Deliver(FeatureWriteAnnouncement.ForFeatures(Own, Org, ["f-2"]));
        (await feed.WaitHandledAsync()).Should().BeTrue();
        (await feed.WaitHandledAsync()).Should().BeTrue();

        caches.Calls.Select(c => c.Kind).Should().Equal(RecordingFeatureCacheRefresh.Reconcile, RecordingFeatureCacheRefresh.Features);
        caches.Calls[1].FeatureIds.Should().Equal("f-1");
        await listener.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ARefusedSubscription_IsRetried_DoublingTheDelayUpToItsMaximum_AndAfterASuccessFromTheFirstDelayAgain()
    {
        using var measured = new FeatureCacheMeasurements();
        var (listener, feed, caches, time) = Create();
        using var stopping = listener;
        feed.RefuseSubscriptions = 4;

        await listener.StartAsync(CancellationToken.None);
        for (var refused = 1; refused <= 4; refused++)
        {
            await time.WaitForDelaysAsync(refused);
            feed.Subscriptions.Should().Be(refused, "nothing is retried before its delay elapses");
            time.Advance(time.Delays[refused - 1]);
        }

        (await feed.WaitSubscribedAsync()).Should().BeTrue();
        feed.Subscriptions.Should().Be(5);
        caches.CountOf(RecordingFeatureCacheRefresh.Reconcile).Should().Be(1);
        feed.Drop();
        await time.WaitForDelaysAsync(5);

        time.Delays.Should().Equal(OneSecond, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(4), OneSecond);
        measured.Count(FeatureCacheMetrics.ReconnectsName).Should().BeGreaterThanOrEqualTo(5);
        await listener.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AFailedReRead_EndsTheSubscription_AndTheNextOneReconciles()
    {
        var (listener, feed, caches, time) = Create();
        using var stopping = listener;
        await listener.StartAsync(CancellationToken.None);
        (await feed.WaitSubscribedAsync()).Should().BeTrue();
        caches.FailNext(RecordingFeatureCacheRefresh.Features, new InvalidOperationException("The database is down."));

        feed.Deliver(FeatureWriteAnnouncement.ForFeatures("replica-peer", Org, ["f-1"]));
        await time.WaitForDelaysAsync(1);
        time.Advance(OneSecond);
        (await feed.WaitSubscribedAsync()).Should().BeTrue();

        feed.Subscriptions.Should().Be(2);
        caches.Calls.Select(c => c.Kind).Should().Equal(
            RecordingFeatureCacheRefresh.Reconcile, RecordingFeatureCacheRefresh.Features, RecordingFeatureCacheRefresh.Reconcile);
        await listener.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ASubscriptionWhoseReconcileFails_DoesNotResetTheDelay()
    {
        var (listener, feed, caches, time) = Create();
        using var stopping = listener;
        feed.RefuseSubscriptions = 1;
        caches.FailNext(RecordingFeatureCacheRefresh.Reconcile, new InvalidOperationException("The database is down."));

        await listener.StartAsync(CancellationToken.None);
        await time.WaitForDelaysAsync(1);
        time.Advance(OneSecond);
        await time.WaitForDelaysAsync(2);
        time.Advance(TimeSpan.FromSeconds(2));
        (await feed.WaitSubscribedAsync()).Should().BeTrue();
        feed.Drop();
        await time.WaitForDelaysAsync(3);

        time.Delays.Should().Equal(OneSecond, TimeSpan.FromSeconds(2), OneSecond);
        feed.Subscriptions.Should().Be(3);
        await listener.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task StoppingTheHost_WhileListening_EndsTheLoop_AndTheSubscription()
    {
        var (listener, feed, _, time) = Create();
        using var stopping = listener;
        await listener.StartAsync(CancellationToken.None);
        (await feed.WaitSubscribedAsync()).Should().BeTrue();

        await listener.StopAsync(CancellationToken.None);

        listener.ExecuteTask!.Status.Should().Be(TaskStatus.RanToCompletion);
        feed.Cancelled.Should().BeTrue();
        time.Delays.Should().BeEmpty("a stop is not a lost subscription");
    }

    [Fact]
    public async Task StoppingTheHost_WhileBackingOff_EndsTheLoop_WithoutAnotherSubscription()
    {
        var (listener, feed, _, time) = Create();
        using var stopping = listener;
        feed.RefuseSubscriptions = 100;
        await listener.StartAsync(CancellationToken.None);
        await time.WaitForDelaysAsync(1);

        await listener.StopAsync(CancellationToken.None);

        listener.ExecuteTask!.Status.Should().Be(TaskStatus.RanToCompletion);
        feed.Subscriptions.Should().Be(1);
    }

    [Fact]
    public void TheConstructor_RefusesMissingDependencies_AndInvalidOptions()
    {
        var feed = new FakeFeatureWriteFeed();
        var sync = new FeatureCacheSync(new RecordingFeatureCacheRefresh(), Own, TimeProvider.System, NullLogger<FeatureCacheSync>.Instance);
        var logger = NullLogger<FeatureCacheListener>.Instance;

        FluentActions.Invoking(() => new FeatureCacheListener(null!, sync, Options, TimeProvider.System, logger)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new FeatureCacheListener(feed, null!, Options, TimeProvider.System, logger)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new FeatureCacheListener(feed, sync, null!, TimeProvider.System, logger)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new FeatureCacheListener(feed, sync, Options, null!, logger)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new FeatureCacheListener(feed, sync, Options, TimeProvider.System, null!)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new FeatureCacheListener(feed, sync, Options with { ReconnectDelay = TimeSpan.Zero }, TimeProvider.System, logger))
            .Should().Throw<ArgumentOutOfRangeException>();
    }

    private static (FeatureCacheListener Listener, FakeFeatureWriteFeed Feed, RecordingFeatureCacheRefresh Caches, RecordingTimeProvider Time) Create()
    {
        var feed = new FakeFeatureWriteFeed();
        var caches = new RecordingFeatureCacheRefresh();
        var time = new RecordingTimeProvider();
        var sync = new FeatureCacheSync(caches, Own, TimeProvider.System, NullLogger<FeatureCacheSync>.Instance);
        return (new FeatureCacheListener(feed, sync, Options, time, NullLogger<FeatureCacheListener>.Instance), feed, caches, time);
    }
}
