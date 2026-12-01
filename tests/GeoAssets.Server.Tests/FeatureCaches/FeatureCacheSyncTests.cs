using FluentAssertions;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Server.Modules.PostgresSpatial;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// XD01-508 — <see cref="FeatureCacheSync"/> over a <see cref="RecordingFeatureCacheRefresh"/>: another replica's ids
/// re-read only those features in the announced scope, its whole-scope write that scope, an unreadable announcement and
/// every (re)subscription every loaded cache; this replica's own announcements are skipped whatever they name; a failed
/// re-read is counted and rethrown (ending the subscription), a cancelled one rethrown uncounted; and every outcome is
/// measured on <see cref="FeatureCacheMetrics"/>.
/// </summary>
[Collection(FeatureCacheCollection.Name)]
public sealed class FeatureCacheSyncTests
{
    private const string Own = "replica-own";
    private const string Peer = "replica-peer";
    private static readonly Guid Org = Guid.Parse("0a0b0c0d-0000-4000-8000-000000000508");

    // ── Another replica's announcements ───────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APeersIds_ReReadOnlyThoseFeatures_InTheAnnouncedScope(bool shared)
    {
        var scope = shared ? Guid.Empty : Org;
        var (sut, caches) = Create();

        await sut.ApplyAsync(FeatureWriteAnnouncement.ForFeatures(Peer, scope, ["f-1", "f-2"]), CancellationToken.None);

        caches.Calls.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Kind = RecordingFeatureCacheRefresh.Features, OrganizationId = scope, FeatureIds = new[] { "f-1", "f-2" } },
            options => options.WithStrictOrdering());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APeersWholeScope_ReReadsThatScope(bool shared)
    {
        var scope = shared ? Guid.Empty : Org;
        var (sut, caches) = Create();

        await sut.ApplyAsync(FeatureWriteAnnouncement.ForScope(Peer, scope), CancellationToken.None);

        caches.Calls.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Kind = RecordingFeatureCacheRefresh.Scope, OrganizationId = scope });
    }

    [Theory]
    [InlineData(Peer)]
    [InlineData("")]
    public async Task AnUnknownWrite_ReconcilesEveryLoadedCache(string origin)
    {
        var (sut, caches) = Create();

        await sut.ApplyAsync(FeatureWriteAnnouncement.Unknown(origin), CancellationToken.None);

        caches.Calls.Should().ContainSingle().Which.Kind.Should().Be(RecordingFeatureCacheRefresh.Reconcile);
    }

    [Fact]
    public async Task AnUnreadablePayload_DecodedFromTheWire_ReconcilesEveryLoadedCache()
    {
        var (sut, caches) = Create();

        await sut.ApplyAsync(FeatureWriteNotifications.Decode("{not json"), CancellationToken.None);

        caches.CountOf(RecordingFeatureCacheRefresh.Reconcile).Should().Be(1);
    }

    [Fact]
    public async Task AnOriginDifferingOnlyInCase_IsAnotherReplicas()
    {
        var (sut, caches) = Create();

        await sut.ApplyAsync(FeatureWriteAnnouncement.ForFeatures(Own.ToUpperInvariant(), Org, ["f-1"]), CancellationToken.None);

        caches.CountOf(RecordingFeatureCacheRefresh.Features).Should().Be(1);
    }

    [Fact]
    public async Task TheCallersToken_IsHandedToTheReRead()
    {
        var (sut, caches) = Create();
        using var cts = new CancellationTokenSource();

        await sut.ApplyAsync(FeatureWriteAnnouncement.ForFeatures(Peer, Org, ["f-1"]), cts.Token);

        caches.LastToken.Should().Be(cts.Token);
    }

    // ── This replica's own announcements ──────────────────────────────────────

    [Fact]
    public async Task OwnAnnouncements_AreSkipped_WhateverTheyName()
    {
        using var measured = new FeatureCacheMeasurements();
        var (sut, caches) = Create();

        await sut.ApplyAsync(FeatureWriteAnnouncement.ForFeatures(Own, Org, ["f-1"]), CancellationToken.None);
        await sut.ApplyAsync(FeatureWriteAnnouncement.ForScope(Own, Guid.Empty), CancellationToken.None);
        await sut.ApplyAsync(FeatureWriteAnnouncement.Unknown(Own), CancellationToken.None);

        caches.Calls.Should().BeEmpty("this replica refreshed its caches when it wrote");
        measured.Count(FeatureCacheMetrics.ReceivedName, "outcome=ignored_own").Should().BeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public void TheOrigin_IsTheOneGiven()
    {
        Create().Sync.Origin.Should().Be(Own);
    }

    // ── Subscriptions ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ASubscription_ReconcilesEveryLoadedCache()
    {
        using var measured = new FeatureCacheMeasurements();
        var (sut, caches) = Create();

        await sut.OnSubscribedAsync(CancellationToken.None);

        caches.Calls.Should().ContainSingle().Which.Kind.Should().Be(RecordingFeatureCacheRefresh.Reconcile);
        measured.Count(FeatureCacheMetrics.RefreshesName, "kind=reconcile", "outcome=completed").Should().BeGreaterThanOrEqualTo(1);
    }

    // ── Failures ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(RecordingFeatureCacheRefresh.Features, FeatureCacheMetrics.Ids)]
    [InlineData(RecordingFeatureCacheRefresh.Scope, FeatureCacheMetrics.Scope)]
    [InlineData(RecordingFeatureCacheRefresh.Reconcile, FeatureCacheMetrics.Reconcile)]
    public async Task AFailedReRead_IsCountedAndRethrown(string call, string kind)
    {
        using var measured = new FeatureCacheMeasurements();
        var (sut, caches) = Create();
        var failure = new InvalidOperationException("The database is down.");
        caches.FailNext(call, failure);

        var act = () => sut.ApplyAsync(AnnouncementCalling(call), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        measured.Count(FeatureCacheMetrics.RefreshesName, $"kind={kind}", "outcome=failed").Should().Be(1);
        measured.Count(FeatureCacheMetrics.RefreshDurationName, $"kind={kind}", "outcome=failed").Should().Be(1);
    }

    [Fact]
    public Task AFailedSubscriptionReconcile_IsRethrown()
    {
        var (sut, caches) = Create();
        caches.FailNext(RecordingFeatureCacheRefresh.Reconcile, new TimeoutException("Slow."));

        var act = () => sut.OnSubscribedAsync(CancellationToken.None);

        return act.Should().ThrowAsync<TimeoutException>();
    }

    [Fact]
    public async Task ACancelledReRead_IsRethrown_AndNotCountedAsFailed()
    {
        using var measured = new FeatureCacheMeasurements();
        var (sut, caches) = Create();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        caches.FailNext(RecordingFeatureCacheRefresh.Scope, new OperationCanceledException(cts.Token));

        var act = () => sut.ApplyAsync(FeatureWriteAnnouncement.ForScope(Peer, Org), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        measured.Count(FeatureCacheMetrics.RefreshesName, "kind=scope", "outcome=failed").Should().Be(0, "the host is stopping; nothing failed");
    }

    [Fact]
    public async Task ACancellationTheCallerDidNotAskFor_IsAFailure()
    {
        using var measured = new FeatureCacheMeasurements();
        var (sut, caches) = Create();
        caches.FailNext(RecordingFeatureCacheRefresh.Features, new TaskCanceledException("A command timed out."));

        var act = () => sut.ApplyAsync(FeatureWriteAnnouncement.ForFeatures(Peer, Org, ["f-1"]), CancellationToken.None);

        await act.Should().ThrowAsync<TaskCanceledException>();
        measured.Count(FeatureCacheMetrics.RefreshesName, "kind=ids", "outcome=failed").Should().Be(1);
    }

    // ── Measurements ──────────────────────────────────────────────────────────

    [Fact]
    public async Task EveryReReadOfAPeersWrite_IsMeasured()
    {
        using var measured = new FeatureCacheMeasurements();
        var (sut, _) = Create();

        await sut.ApplyAsync(FeatureWriteAnnouncement.ForFeatures(Peer, Org, ["f-1"]), CancellationToken.None);
        await sut.ApplyAsync(FeatureWriteAnnouncement.ForScope(Peer, Org), CancellationToken.None);

        measured.Count(FeatureCacheMetrics.ReceivedName, "outcome=applied").Should().BeGreaterThanOrEqualTo(2);
        measured.Count(FeatureCacheMetrics.RefreshesName, "kind=ids", "outcome=completed").Should().BeGreaterThanOrEqualTo(1);
        measured.Count(FeatureCacheMetrics.RefreshesName, "kind=scope", "outcome=completed").Should().BeGreaterThanOrEqualTo(1);
        measured.Count(FeatureCacheMetrics.RefreshDurationName, "kind=ids", "outcome=completed").Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public void TheMetricNames_AreTheContract()
    {
        FeatureCacheMetrics.MeterName.Should().Be("GeoAssets");
        FeatureCacheMetrics.ReceivedName.Should().Be("geoassets.feature_cache.announcements.received");
        FeatureCacheMetrics.RefreshesName.Should().Be("geoassets.feature_cache.refreshes");
        FeatureCacheMetrics.RefreshDurationName.Should().Be("geoassets.feature_cache.refresh.duration");
        FeatureCacheMetrics.ReconnectsName.Should().Be("geoassets.feature_cache.reconnects");
    }

    // ── Arguments ─────────────────────────────────────────────────────────────

    [Fact]
    public void TheConstructor_RefusesMissingDependencies_AndABlankOrigin()
    {
        var caches = new RecordingFeatureCacheRefresh();
        var logger = NullLogger<FeatureCacheSync>.Instance;

        FluentActions.Invoking(() => new FeatureCacheSync(null!, Own, TimeProvider.System, logger)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new FeatureCacheSync(caches, null!, TimeProvider.System, logger)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new FeatureCacheSync(caches, " ", TimeProvider.System, logger)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new FeatureCacheSync(caches, Own, null!, logger)).Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new FeatureCacheSync(caches, Own, TimeProvider.System, null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public Task ApplyAsync_RefusesNoAnnouncement()
    {
        var act = () => Create().Sync.ApplyAsync(null!, CancellationToken.None);

        return act.Should().ThrowAsync<ArgumentNullException>();
    }

    private static FeatureWriteAnnouncement AnnouncementCalling(string call) => call switch
    {
        RecordingFeatureCacheRefresh.Features => FeatureWriteAnnouncement.ForFeatures(Peer, Org, ["f-1"]),
        RecordingFeatureCacheRefresh.Scope => FeatureWriteAnnouncement.ForScope(Peer, Org),
        _ => FeatureWriteAnnouncement.Unknown(Peer),
    };

    private static (FeatureCacheSync Sync, RecordingFeatureCacheRefresh Caches) Create()
    {
        var caches = new RecordingFeatureCacheRefresh();
        return (new FeatureCacheSync(caches, Own, TimeProvider.System, NullLogger<FeatureCacheSync>.Instance), caches);
    }
}
