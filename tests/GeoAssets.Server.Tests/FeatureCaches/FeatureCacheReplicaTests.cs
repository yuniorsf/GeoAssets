using FluentAssertions;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Xunit;
using static GeoAssets.Server.Tests.FeatureCaches.FeatureCacheDatabase;
using static GeoAssets.Server.Tests.FeatureCaches.FeatureCacheReplicaPair;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// XD01-508 end to end — two kernel replicas over one PostGIS database built by the production migrations, B listening
/// through <see cref="PostgresFeatureWriteFeed"/> + <see cref="GeoAssets.Server.Modules.PostgresSpatial.FeatureCacheSync"/>:
/// a feature added, moved and re-attributed, then deleted on A is read so on B within <see cref="FeatureCacheReplica.Bound"/>
/// — in the shared catalog, an organization cached whole and one served from PostgreSQL; an id announcement re-reads only
/// those features (every other cached feature kept, a row changed in SQL without an announcement left stale); a replica
/// never re-reads for its own writes; an organization B has not loaded stays unloaded; and the announcements B missed or
/// could not read are made up by reconciling every cache it has loaded.
/// </summary>
[Collection(FeatureCacheCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class FeatureCacheReplicaTests : IClassFixture<ClassDatabases<FeatureCacheReplicaTests>>
{
    private static readonly Lazy<Task<string>> Database = new(() => CreateAsync(ClassDatabases<FeatureCacheReplicaTests>.Databases));

    [Theory]
    [InlineData(SharedScope)]
    [InlineData(CachedWhole)]
    [InlineData(StoreServed)]
    public async Task AFeatureAddedUpdatedAndDeletedOnA_IsReadSoOnB(string kind)
    {
        await using var pair = await StartAsync(await Database.Value, kind, _ => []);
        var feature = Feature(NewId("life"), pair.Scope);

        pair.Writer.Add(feature);
        await pair.B.AppliedFromAsync(pair.A);
        pair.Reader.GetById(feature.Id).Should().NotBeNull("B re-read the feature A added");

        pair.Writer.Update(Moved(feature, -38.61, -12.81, "energized"));
        await pair.B.AppliedFromAsync(pair.A);
        var updated = pair.Reader.GetById(feature.Id)!;
        updated.Geometry!.NtsGeometry.Coordinate.X.Should().BeApproximately(-38.61, 1e-9);
        updated.Geometry.NtsGeometry.Coordinate.Y.Should().BeApproximately(-12.81, 1e-9);
        updated.Properties.CustomAttributes.Should().Contain("status", "energized");

        pair.Writer.Delete(feature.Id);
        await pair.B.AppliedFromAsync(pair.A);
        pair.Reader.GetById(feature.Id).Should().BeNull("B dropped the feature A deleted");
    }

    [Theory]
    [InlineData(SharedScope)]
    [InlineData(CachedWhole)]
    [InlineData(StoreServed)]
    public async Task AnIdAnnouncement_ReReadsOnlyThoseFeatures(string kind)
    {
        string named = NewId("named"), untouched = NewId("untouched");
        var database = await Database.Value;
        await using var pair = await StartAsync(database, kind, scope => [Feature(named, scope), Feature(untouched, scope)]);
        pair.Reader.GetById(named).Should().NotBeNull();
        var untouchedBefore = pair.Reader.GetById(untouched)!;
        await RenameDirectAsync(database, untouched, "renamed in SQL, never announced");

        pair.Writer.Update(Feature(named, pair.Scope, name: "renamed by A"));
        var heard = await pair.B.AppliedFromAsync(pair.A);

        heard.FeatureIds.Should().Equal(named);
        pair.Reader.GetById(named)!.Properties.Name.Should().Be("renamed by A");
        pair.Reader.GetById(untouched)!.Properties.Name.Should().Be(untouched, "only the announced feature was re-read");
        if (!string.Equals(kind, StoreServed, StringComparison.Ordinal))
            pair.Reader.GetById(untouched).Should().BeSameAs(untouchedBefore, "the cache was not reloaded");
        pair.B.Refreshes.Calls.Should().NotContain(c => c.Kind == RecordingFeatureCacheRefresh.Scope);
        pair.B.Refreshes.CountOf(RecordingFeatureCacheRefresh.Reconcile).Should().Be(1, "only the subscription's");
    }

    [Fact]
    public async Task AReplica_NeverReReadsForItsOwnWrites()
    {
        await using var pair = await StartAsync(await Database.Value, CachedWhole, _ => []);
        await pair.A.ListenAsync();
        var feature = Feature(NewId("own"), pair.Scope);

        pair.Writer.Add(feature);
        await pair.B.AppliedFromAsync(pair.A);
        await pair.A.AppliedFromAsync(pair.A);

        pair.A.Refreshes.Calls.Should().ContainSingle("its subscription's reconcile, and nothing for its own write")
            .Which.Kind.Should().Be(RecordingFeatureCacheRefresh.Reconcile);
        pair.B.Refreshes.CountOf(RecordingFeatureCacheRefresh.Features).Should().Be(1);
        pair.A.For(pair.Scope).GetById(feature.Id).Should().NotBeNull("A refreshed its own cache when it wrote");
    }

    [Fact]
    public async Task AnOrganizationBHasNotLoaded_StaysUnloaded()
    {
        var database = await Database.Value;
        var organization = Guid.NewGuid();
        await SeedAsync(database, Feature(NewId("cold1"), organization), Feature(NewId("cold2"), organization));
        await using var pair = await StartAsync(database, StoreServed, _ => []);
        var feature = Feature(NewId("cold-new"), organization);

        pair.A.For(organization).Add(feature);
        await pair.B.AppliedFromAsync(pair.A);

        pair.B.Refreshes.Calls.Should().Contain(c => c.Kind == RecordingFeatureCacheRefresh.Features && c.OrganizationId == organization);
        pair.B.Catalogs.IsQueryBacked(organization).Should().BeFalse("B never sized it");
        (await pair.B.Catalogs.ReconcileAsync(CancellationToken.None)).Should().Be(2, "the shared catalog and the pair's organization; not the one announced");
        await pair.B.Catalogs.WarmAsync(organization, CancellationToken.None);
        pair.B.Catalogs.IsQueryBacked(organization).Should().BeTrue();
        pair.B.For(organization).GetById(feature.Id).Should().NotBeNull("its first use reads it fresh");
    }

    [Fact]
    public async Task WritesMadeWhileBWasNotListening_AreReconciledWhenItSubscribes()
    {
        string shared = NewId("missed-s"), owned = NewId("missed-o");
        var database = await Database.Value;
        await SeedAsync(database, Feature(shared, Guid.Empty));
        await using var pair = await StartAsync(database, CachedWhole, scope => [Feature(owned, scope)], listen: false);
        pair.B.For(Guid.Empty).GetById(shared).Should().NotBeNull();
        pair.Reader.GetById(owned).Should().NotBeNull();

        pair.A.Shared.Update(Feature(shared, Guid.Empty, name: "shared, renamed unheard"));
        pair.Writer.Update(Feature(owned, pair.Scope, name: "owned, renamed unheard"));
        pair.B.For(Guid.Empty).GetById(shared)!.Properties.Name.Should().Be(shared, "B is not listening yet");
        await pair.B.ListenAsync();

        pair.B.For(Guid.Empty).GetById(shared)!.Properties.Name.Should().Be("shared, renamed unheard");
        pair.Reader.GetById(owned)!.Properties.Name.Should().Be("owned, renamed unheard");
    }

    [Fact]
    public async Task AnUnreadableAnnouncement_ReconcilesEveryLoadedCache()
    {
        string shared = NewId("garbled-s"), owned = NewId("garbled-o");
        var database = await Database.Value;
        await SeedAsync(database, Feature(shared, Guid.Empty));
        await using var pair = await StartAsync(database, CachedWhole, scope => [Feature(owned, scope)]);
        pair.Reader.GetById(owned).Should().NotBeNull();
        await RenameDirectAsync(database, shared, "shared, renamed in SQL");
        await RenameDirectAsync(database, owned, "owned, renamed in SQL");

        await NotifyAsync(database, "{\"o\":");
        var heard = await pair.B.AppliedFromAsync(string.Empty);

        heard.Extent.Should().Be(FeatureWriteExtent.Unknown);
        pair.B.For(Guid.Empty).GetById(shared)!.Properties.Name.Should().Be("shared, renamed in SQL");
        pair.Reader.GetById(owned)!.Properties.Name.Should().Be("owned, renamed in SQL");
    }
}
