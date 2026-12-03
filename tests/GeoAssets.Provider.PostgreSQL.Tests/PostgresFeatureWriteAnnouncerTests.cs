using System.Diagnostics.Metrics;
using FluentAssertions;
using GeoAssets.Core.FeatureImport;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Providers;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static GeoAssets.Provider.PostgreSQL.Tests.QueryModeHarness;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// XD01-508 — what each PostgreSQL feature writer announces with a <see cref="FeatureWriteAnnouncer"/>, heard through the
/// production <see cref="PostgresFeatureWriteFeed"/> on the collection's PostGIS instance: a single write its id, a bulk
/// write its ids (its whole scope past <see cref="FeatureWriteNotifications.MaxPayloadBytes"/>), a load or clear its whole
/// scope, a mutation batch its ids once, an import's completion its organization's scope — each in the writer's scope
/// (<see cref="Guid.Empty"/> = shared). Nothing is announced for a write that fails or rolls back, a batch already applied,
/// an import's chunk, a write inside a transaction its caller owns, or a writer without an announcer.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class PostgresFeatureWriteAnnouncerTests(PostgresContainerFixture fixture)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly QueryModeHarness _harness = new(fixture);

    // ── Single and bulk writes ────────────────────────────────────────────────

    [Fact]
    public async Task Add_AnnouncesTheFeature_InTheSharedScope()
    {
        var announcer = NewAnnouncer();
        var feature = Feature(NewWorld(), NewId("add"), Guid.Empty, 0);
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);
        await using var sut = NewSharedProvider(announcer);

        sut.Add(feature);

        AssertFeatures(await probe.NextFromAsync(announcer.Origin), Guid.Empty, feature.Id);
    }

    [Fact]
    public async Task Update_AnnouncesTheFeature()
    {
        var announcer = NewAnnouncer();
        var world = NewWorld();
        var feature = Feature(world, NewId("upd"), Guid.Empty, 0);
        await _harness.SeedAsync(feature);
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);
        await using var sut = NewSharedProvider(announcer);

        sut.Update(Feature(world, feature.Id, Guid.Empty, 0.01));

        AssertFeatures(await probe.NextFromAsync(announcer.Origin), Guid.Empty, feature.Id);
    }

    [Fact]
    public async Task Delete_AnnouncesTheFeature_AndAnUnknownIdNothing()
    {
        var announcer = NewAnnouncer();
        var feature = Feature(NewWorld(), NewId("del"), Guid.Empty, 0);
        await _harness.SeedAsync(feature);
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);
        await using var sut = NewSharedProvider(announcer);

        sut.Delete(NewId("never"));
        sut.Delete(feature.Id);

        var heard = Of(announcer, await probe.HeardBeforeSentinelAsync());
        heard.Should().ContainSingle();
        AssertFeatures(heard[0], Guid.Empty, feature.Id);
    }

    [Fact]
    public async Task AddRange_AnnouncesItsInsertedAndUpdatedIds_Once()
    {
        var announcer = NewAnnouncer();
        var world = NewWorld();
        var existing = Feature(world, NewId("r-old"), Guid.Empty, 0);
        await _harness.SeedAsync(existing);
        var inserted = Feature(world, NewId("r-new"), Guid.Empty, 0.001);
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);
        await using var sut = NewSharedProvider(announcer);

        sut.AddRange([inserted, Feature(world, existing.Id, Guid.Empty, 0.002)]);

        var heard = Of(announcer, await probe.HeardBeforeSentinelAsync());
        heard.Should().ContainSingle();
        AssertFeatures(heard[0], Guid.Empty, inserted.Id, existing.Id);
    }

    [Fact]
    public async Task AddRange_OverThePayloadLimit_AnnouncesTheWholeScope()
    {
        var announcer = NewAnnouncer();
        var world = NewWorld();
        var features = Enumerable.Range(0, 250).Select(i => Feature(world, NewId($"big{i:D3}"), Guid.Empty, i * 1e-5)).ToList();
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);
        await using var sut = NewSharedProvider(announcer);

        sut.AddRange(features);

        AssertScope(await probe.NextFromAsync(announcer.Origin), Guid.Empty);
    }

    [Fact]
    public async Task AnOrganizationsWrites_AreAnnouncedInItsScope_ItsClearAndLoadAsTheWholeScope()
    {
        var announcer = NewAnnouncer();
        var world = NewWorld();
        var feature = Feature(world, NewId("org"), world.Org, 0);
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);
        await using var catalogs = NewCatalogs(announcer);
        var catalog = catalogs.For(world.Org);

        catalog.Add(feature);
        AssertFeatures(await probe.NextFromAsync(announcer.Origin), world.Org, feature.Id);

        catalog.LoadAll([Feature(world, NewId("loaded"), world.Org, 0.001)]);
        AssertScope(await probe.NextFromAsync(announcer.Origin), world.Org);

        catalog.Clear();
        AssertScope(await probe.NextFromAsync(announcer.Origin), world.Org);
        (await _harness.RowAsync(feature.Id)).Should().BeNull();
    }

    // ── Nothing announced ─────────────────────────────────────────────────────

    [Fact]
    public async Task AFailedWrite_AnnouncesNothing()
    {
        var announcer = NewAnnouncer();
        var feature = Feature(NewWorld(), NewId("dup"), Guid.Empty, 0);
        await _harness.SeedAsync(feature);
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);
        await using var sut = NewSharedProvider(announcer);

        var act = () => sut.Add(feature);

        act.Should().Throw<DbUpdateException>("the id is taken");
        Of(announcer, await probe.HeardBeforeSentinelAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task AWriterWithoutAnAnnouncer_AnnouncesNothing()
    {
        var feature = Feature(NewWorld(), NewId("quiet"), Guid.Empty, 0);
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);
        await using var sut = NewSharedProvider(announcer: null);

        sut.Add(feature);
        sut.Delete(feature.Id);

        (await probe.HeardBeforeSentinelAsync()).Should().BeEmpty("no write of this collection's other tests runs meanwhile");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWriteInsideItsCallersTransaction_IsLeftToThatCallerToAnnounce(bool commit)
    {
        var announcer = NewAnnouncer();
        var feature = Feature(NewWorld(), NewId("tx"), Guid.Empty, 0);
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);
        var options = fixture.CreateOptions();
        await using var db = new GeoAssetsDbContext(options);
        await using var sut = new PostgresAssetProvider(db, options, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System, null, announcer);

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            sut.Add(feature);
            if (commit) await transaction.CommitAsync();
            else await transaction.RollbackAsync();
        }

        (await _harness.RowAsync(feature.Id) is not null).Should().Be(commit);
        Of(announcer, await probe.HeardBeforeSentinelAsync()).Should().BeEmpty();
    }

    // ── Mutation batches ──────────────────────────────────────────────────────

    [Fact]
    public async Task AnOrganizationsBatch_IsAnnouncedOnce_WithEveryFeatureItWrote_AndItsReplayNotAtAll()
    {
        var announcer = NewAnnouncer();
        var world = NewWorld();
        var existing = Feature(world, NewId("b-old"), world.Org, 0);
        await _harness.SeedAsync(existing);
        var created = NewId("b-new");
        var batch = Batch(world.Org, Upsert(created, world.AssetType), SetAttributes(existing.Id, ("status", "energized")));
        var sut = new PostgresAssetMutationBatchApplier(fixture.CreateOptions(), NullLoggerFactory.Instance, TimeProvider.System, null, announcer);
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);

        await sut.ApplyAsync(batch, CancellationToken.None);
        await sut.ApplyAsync(batch, CancellationToken.None);

        var heard = Of(announcer, await probe.HeardBeforeSentinelAsync());
        heard.Should().ContainSingle("a replayed batch writes nothing");
        heard[0].OrganizationId.Should().Be(world.Org);
        heard[0].Extent.Should().Be(FeatureWriteExtent.Features);
        heard[0].FeatureIds.Should().BeEquivalentTo([created, existing.Id]);
    }

    [Fact]
    public async Task ARejectedBatch_RollsBack_AndAnnouncesNothing()
    {
        var announcer = NewAnnouncer();
        var world = NewWorld();
        var created = NewId("b-rolled");
        var batch = Batch(world.Org, Upsert(created, world.AssetType), SetAttributes(NewId("missing"), ("status", "x")));
        var sut = new PostgresAssetMutationBatchApplier(fixture.CreateOptions(), NullLoggerFactory.Instance, TimeProvider.System, null, announcer);
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);

        var act = () => sut.ApplyAsync(batch, CancellationToken.None);

        await act.Should().ThrowAsync<KeyNotFoundException>();
        (await _harness.RowAsync(created)).Should().BeNull();
        Of(announcer, await probe.HeardBeforeSentinelAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ASharedBatch_IsAnnouncedInTheSharedScope()
    {
        var announcer = NewAnnouncer();
        var world = NewWorld();
        var created = NewId("sb-new");
        var sut = new PostgresAssetMutationBatchApplier(fixture.CreateOptions(), NullLoggerFactory.Instance, TimeProvider.System, null, announcer);
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);

        await sut.ApplySharedAsync(Batch(world.Org, Upsert(created, world.AssetType)), CancellationToken.None);

        AssertFeatures(await probe.NextFromAsync(announcer.Origin), Guid.Empty, created);
    }

    // ── Bulk imports ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(FeatureImportCompletionMode.Merge)]
    [InlineData(FeatureImportCompletionMode.ReplaceScope)]
    public async Task AnImport_AnnouncesNothingForItsChunks_AndItsOrganizationsWholeScopeOnCompletion(FeatureImportCompletionMode mode)
    {
        var announcer = NewAnnouncer();
        var world = NewWorld();
        var type = await NewPointTypeAsync();
        var sut = new PostgresFeatureBulkImporter(fixture.CreateOptions(), TimeProvider.System, featureWrites: announcer);
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);

        await sut.ImportChunkAsync(
            new FeatureImportChunkRequest(world.Org, "import-1", "scope-1", [Feature(world, NewId("imp"), world.Org, 0, type)]), CancellationToken.None);
        Of(announcer, await probe.HeardBeforeSentinelAsync()).Should().BeEmpty("a chunk refreshes nothing");

        await sut.CompleteAsync(new FeatureImportCompletion(world.Org, "import-1", "scope-1", mode), CancellationToken.None);

        AssertScope(await probe.NextFromAsync(announcer.Origin), world.Org);
    }

    // ── Composition ───────────────────────────────────────────────────────────

    [Fact]
    public async Task TheProviderFactory_HandsItsAnnouncerToTheProvidersItBuilds()
    {
        var announcer = NewAnnouncer();
        var feature = Feature(NewWorld(), NewId("factory"), Guid.Empty, 0);
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);
        var provider = await new PostgresProviderFactory(NullLoggerFactory.Instance, TimeProvider.System, null, announcer)
            .CreateAsync(fixture.ConnectionString, warmCache: false);
        await using var disposable = (IAsyncDisposable)provider;

        provider.Add(feature);

        AssertFeatures(await probe.NextFromAsync(announcer.Origin), Guid.Empty, feature.Id);
    }

    [Fact]
    public async Task EveryAnnouncement_IsCounted_ByWriterAndExtentSent()
    {
        var sent = new List<(string Writer, string Extent)>();
        using var meter = SentCounter(sent);
        var announcer = NewAnnouncer();
        var world = NewWorld();
        await using var probe = await FeatureWriteFeedProbe.StartAsync(fixture.ConnectionString);
        await using (var sut = NewSharedProvider(announcer))
        {
            sut.Add(Feature(world, NewId("m1"), Guid.Empty, 0));
            sut.AddRange([.. Enumerable.Range(0, 250).Select(i => Feature(world, NewId($"m{i:D3}"), Guid.Empty, 0.001))]);
        }

        await new PostgresAssetMutationBatchApplier(fixture.CreateOptions(), NullLoggerFactory.Instance, TimeProvider.System, null, announcer)
            .ApplyAsync(Batch(world.Org, Upsert(NewId("m-batch"), world.AssetType)), CancellationToken.None);
        await new PostgresFeatureBulkImporter(fixture.CreateOptions(), TimeProvider.System, featureWrites: announcer)
            .CompleteAsync(new FeatureImportCompletion(world.Org, "import-m", "scope-m", FeatureImportCompletionMode.Merge), CancellationToken.None);
        await probe.HeardBeforeSentinelAsync();

        lock (sent)
        {
            sent.Should().Equal(("provider", "features"), ("provider", "scope"), ("mutation-batch", "features"), ("bulk-import", "scope"));
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static FeatureWriteAnnouncer NewAnnouncer() => new("writer-" + Guid.NewGuid().ToString("N"));

    private static List<FeatureWriteAnnouncement> Of(FeatureWriteAnnouncer announcer, IEnumerable<FeatureWriteAnnouncement> heard) =>
        [.. heard.Where(a => string.Equals(a.Origin, announcer.Origin, StringComparison.Ordinal))];

    private static void AssertFeatures(FeatureWriteAnnouncement announcement, Guid scope, params string[] ids)
    {
        announcement.OrganizationId.Should().Be(scope);
        announcement.Extent.Should().Be(FeatureWriteExtent.Features);
        announcement.FeatureIds.Should().Equal(ids);
    }

    private static void AssertScope(FeatureWriteAnnouncement announcement, Guid scope)
    {
        announcement.OrganizationId.Should().Be(scope);
        announcement.Extent.Should().Be(FeatureWriteExtent.Scope);
        announcement.FeatureIds.Should().BeEmpty();
    }

    private PostgresAssetProvider NewSharedProvider(FeatureWriteAnnouncer? announcer)
    {
        var options = fixture.CreateOptions();
        return new PostgresAssetProvider(new GeoAssetsDbContext(options), options, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System, null, announcer);
    }

    private QueryCatalogs NewCatalogs(FeatureWriteAnnouncer announcer)
    {
        var shared = new ValidatingAssetProvider(NewSharedProvider(announcer: null));
        return new QueryCatalogs(
            new PostgresOrganizationAssetCatalogs(
                fixture.CreateOptions(), shared, NullLoggerFactory.Instance, TimeProvider.System, null, new OrganizationCatalogOptions(), announcer),
            shared);
    }

    private async Task<string> NewPointTypeAsync()
    {
        var type = new AssetType { Id = Guid.NewGuid(), Name = "announce-" + Guid.NewGuid().ToString("N"), AllowedGeometryType = GeometryType.Point };
        await using var provider = NewSharedProvider(announcer: null);
        provider.AddAssetType(type);
        return type.Id.ToString();
    }

    private static AssetFeatureMutationItem Upsert(string featureId, string assetType) => new(
        FeatureId: featureId,
        MutationKind: AssetMutationKind.UpsertFeature,
        Name: "created",
        AssetTypeId: assetType,
        Description: string.Empty,
        LayerId: string.Empty,
        Geometry: AssetGeometrySnapshot.Point(-38.5, -12.9),
        TopologyEdges: [],
        CustomAttributes: new Dictionary<string, string>(StringComparer.Ordinal));

    private static AssetFeatureMutationItem SetAttributes(string featureId, params (string Key, string Value)[] attributes) => new(
        FeatureId: featureId,
        MutationKind: AssetMutationKind.UpdateAttributes,
        Name: string.Empty,
        AssetTypeId: string.Empty,
        Description: string.Empty,
        LayerId: string.Empty,
        Geometry: null,
        TopologyEdges: [],
        CustomAttributes: attributes.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal));

    private static AssetMutationBatchRequestedEvent Batch(Guid organizationId, params AssetFeatureMutationItem[] mutations) =>
        AssetMutationBatchRequestedEvent.Create(
            catalogInstanceId: "default",
            organizationId: organizationId,
            requestedByService: "tests",
            performedByUserId: "operator-1",
            mutations: mutations,
            timeProvider: new FixedClock(Now),
            batchId: Guid.NewGuid(),
            sourceOrderId: null,
            correlationId: "announce-batch");

    private static MeterListener SentCounter(List<(string Writer, string Extent)> sent)
    {
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (string.Equals(instrument.Meter.Name, FeatureWriteAnnouncer.MeterName, StringComparison.Ordinal)
                    && string.Equals(instrument.Name, FeatureWriteAnnouncer.SentCounterName, StringComparison.Ordinal))
                    l.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            string? writer = null;
            string? extent = null;
            foreach (var tag in tags)
            {
                if (string.Equals(tag.Key, "writer", StringComparison.Ordinal)) writer = tag.Value as string;
                else if (string.Equals(tag.Key, "extent", StringComparison.Ordinal)) extent = tag.Value as string;
            }

            lock (sent) sent.Add((writer ?? string.Empty, extent ?? string.Empty));
        });
        listener.Start();
        return listener;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
