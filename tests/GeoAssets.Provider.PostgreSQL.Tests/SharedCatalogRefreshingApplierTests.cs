using FluentAssertions;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Services;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static GeoAssets.Provider.PostgreSQL.Tests.QueryModeHarness;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// <see cref="SharedCatalogRefreshingApplier"/> (XD01-507) against the collection's migrated PostGIS instance: a shared
/// batch is applied whole, then the shared catalog's cached copies of exactly its features are brought in line, so the
/// shared catalog — and every organization's catalog through its shared side — serves the batch right away; a batch that
/// fails leaves both the database and the cache as they were.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class SharedCatalogRefreshingApplierTests(PostgresContainerFixture fixture)
{
    private static readonly DateTimeOffset Delivery = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly QueryModeHarness _harness = new(fixture);

    private PostgresAssetMutationBatchApplier NewInner() =>
        new(fixture.CreateOptions(), NullLoggerFactory.Instance, new FixedClock(Delivery));

    private static AssetFeatureMutationItem Item(string featureId, AssetMutationKind kind, string assetType, string name = "") => new(
        FeatureId: featureId,
        MutationKind: kind,
        Name: name,
        AssetTypeId: assetType,
        Description: string.Empty,
        LayerId: string.Empty,
        Geometry: kind == AssetMutationKind.UpsertFeature ? AssetGeometrySnapshot.Point(-38.5, -12.9) : null,
        TopologyEdges: [],
        CustomAttributes: kind == AssetMutationKind.UpdateAttributes
            ? new Dictionary<string, string>(StringComparer.Ordinal) { ["status"] = "energized" }
            : new Dictionary<string, string>(StringComparer.Ordinal));

    private static AssetMutationBatchRequestedEvent Batch(params AssetFeatureMutationItem[] mutations) =>
        AssetMutationBatchRequestedEvent.Create(
            catalogInstanceId: "default",
            organizationId: Guid.Empty,
            requestedByService: "tests",
            performedByUserId: "operator-1",
            mutations: mutations,
            timeProvider: new FixedClock(Delivery),
            batchId: Guid.NewGuid(),
            sourceOrderId: null,
            correlationId: "shared-refresh");

    [Fact]
    public async Task ApplySharedAsync_TheSharedCatalogServesTheBatchRightAway_AndTheOtherCachedFeaturesAreKept()
    {
        var world = NewWorld();
        var updated = Feature(world, NewId("upd"), Guid.Empty, 0);
        var removed = Feature(world, NewId("del"), Guid.Empty, 0.001);
        var untouched = Feature(world, NewId("keep"), Guid.Empty, 0.002);
        await _harness.SeedAsync(updated, removed, untouched);
        await using var catalogs = await _harness.NewCatalogsAsync(fullCacheMaxFeatures: 1_000_000);
        var shared = catalogs.For(Guid.Empty);
        var untouchedBefore = shared.GetById(untouched.Id);
        var created = NewId("new");
        var sut = new SharedCatalogRefreshingApplier(NewInner(), catalogs.Sut);

        var applied = await sut.ApplySharedAsync(Batch(
            Item(created, AssetMutationKind.UpsertFeature, world.AssetType, "created"),
            Item(updated.Id, AssetMutationKind.UpdateAttributes, world.AssetType),
            Item(removed.Id, AssetMutationKind.Decommission, world.AssetType)), CancellationToken.None);

        applied.AppliedItems.Should().HaveCount(3);
        shared.GetById(created)!.Properties.Name.Should().Be("created");
        shared.GetById(updated.Id)!.Properties.CustomAttributes.Should().Contain("status", "energized");
        shared.GetById(removed.Id).Should().BeNull();
        shared.GetById(untouched.Id).Should().BeSameAs(untouchedBefore);
        catalogs.For(world.Org).GetById(created).Should().NotBeNull("an organization reads the shared feature through its shared side");
    }

    [Fact]
    public async Task ApplySharedAsync_WithoutTheRefresh_TheLoadedSharedCacheWouldServeTheOldCopy()
    {
        var world = NewWorld();
        await using var catalogs = await _harness.NewCatalogsAsync(fullCacheMaxFeatures: 1_000_000);
        var created = NewId("raw");

        await NewInner().ApplySharedAsync(Batch(Item(created, AssetMutationKind.UpsertFeature, world.AssetType, "raw")), CancellationToken.None);

        catalogs.For(Guid.Empty).GetById(created).Should().BeNull("the raw applier writes through a provider of its own; the refresh is what brings the cache in line");
        await catalogs.Sut.RefreshSharedAsync([created], CancellationToken.None);
        catalogs.For(Guid.Empty).GetById(created).Should().NotBeNull();
    }

    [Fact]
    public async Task ApplySharedAsync_ABatchThatFails_LeavesTheDatabaseAndTheCacheAsTheyWere()
    {
        var world = NewWorld();
        var kept = Feature(world, NewId("kept"), Guid.Empty, 0);
        await _harness.SeedAsync(kept);
        await using var catalogs = await _harness.NewCatalogsAsync(fullCacheMaxFeatures: 1_000_000);
        var keptBefore = catalogs.For(Guid.Empty).GetById(kept.Id);
        var created = NewId("failed");
        var sut = new SharedCatalogRefreshingApplier(NewInner(), catalogs.Sut);

        var act = () => sut.ApplySharedAsync(Batch(
            Item(created, AssetMutationKind.UpsertFeature, world.AssetType, "created"),
            Item(kept.Id, AssetMutationKind.UpdateAttributes, world.AssetType),
            Item(NewId("missing"), AssetMutationKind.UpdateAttributes, world.AssetType)), CancellationToken.None);

        await act.Should().ThrowAsync<KeyNotFoundException>();
        (await _harness.RowAsync(created)).Should().BeNull();
        catalogs.For(Guid.Empty).GetById(created).Should().BeNull();
        catalogs.For(Guid.Empty).GetById(kept.Id).Should().BeSameAs(keptBefore);
    }

    [Fact]
    public async Task ApplySharedAsync_ABatchReplayed_AnswersTheRecordedResult()
    {
        var world = NewWorld();
        await using var catalogs = await _harness.NewCatalogsAsync(fullCacheMaxFeatures: 1_000_000);
        var created = NewId("replay");
        var sut = new SharedCatalogRefreshingApplier(NewInner(), catalogs.Sut);
        var batch = Batch(Item(created, AssetMutationKind.UpsertFeature, world.AssetType, "created"));

        var first = await sut.ApplySharedAsync(batch, CancellationToken.None);
        var second = await sut.ApplySharedAsync(batch, CancellationToken.None);

        second.AppliedAtUtc.Should().Be(first.AppliedAtUtc);
        second.AppliedItems.Should().BeEquivalentTo(first.AppliedItems, options => options.WithStrictOrdering());
        catalogs.For(Guid.Empty).GetById(created)!.Properties.Name.Should().Be("created");
    }

    [Fact]
    public async Task ApplySharedAsync_NullBatch_Throws()
    {
        await using var catalogs = await _harness.NewCatalogsAsync(fullCacheMaxFeatures: 1_000_000);
        var sut = new SharedCatalogRefreshingApplier(NewInner(), catalogs.Sut);

        var act = () => sut.ApplySharedAsync(null!, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task Constructor_NullArguments_Throw()
    {
        await using var catalogs = await _harness.NewCatalogsAsync(fullCacheMaxFeatures: 1_000_000);

        ((Action)(() => _ = new SharedCatalogRefreshingApplier(null!, catalogs.Sut)))
            .Should().Throw<ArgumentNullException>().WithParameterName("inner");
        ((Action)(() => _ = new SharedCatalogRefreshingApplier(NewInner(), null!)))
            .Should().Throw<ArgumentNullException>().WithParameterName("catalogs");
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
