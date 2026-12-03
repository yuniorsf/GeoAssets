using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static GeoAssets.Provider.PostgreSQL.Tests.QueryModeHarness;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// <see cref="PostgresAssetMutationBatchApplier.ApplySharedAsync"/> (XD01-507) against the collection's migrated PostGIS
/// instance: a batch is applied to the shared catalog — the rows no organization owns — whatever organization it names,
/// in one transaction with its idempotency record: whole or not at all, recorded once, its replay answering the recorded
/// result. <see cref="PostgresAssetMutationBatchApplier.ApplyAsync"/>, the saga's entry, still refuses a batch naming no
/// organization. Each test uses features, asset types and batches of its own, so nothing is truncated.
/// </summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class PostgresSharedMutationBatchApplierTests(PostgresContainerFixture fixture)
{
    private static readonly DateTimeOffset FirstDelivery = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly QueryModeHarness _harness = new(fixture);

    private PostgresAssetMutationBatchApplier NewSut(TimeProvider? clock = null) =>
        new(fixture.CreateOptions(), NullLoggerFactory.Instance, clock ?? new SettableClock(FirstDelivery));

    private static AssetFeatureMutationItem Upsert(string featureId, string assetType, string name, AssetGeometrySnapshot? geometry = null) => new(
        FeatureId: featureId,
        MutationKind: AssetMutationKind.UpsertFeature,
        Name: name,
        AssetTypeId: assetType,
        Description: string.Empty,
        LayerId: string.Empty,
        Geometry: geometry ?? AssetGeometrySnapshot.Point(-38.5, -12.9),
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
            timeProvider: new SettableClock(FirstDelivery),
            batchId: Guid.NewGuid(),
            sourceOrderId: null,
            correlationId: "shared-batch");

    private async Task<int> RecordsAsync(Guid batchId)
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        return await db.AppliedMutationBatches.CountAsync(row => row.BatchId == batchId);
    }

    private async Task<Dictionary<string, string>> AttributesAsync(string featureId)
    {
        await using var db = new GeoAssetsDbContext(fixture.CreateOptions());
        var json = await db.GeoEntities.IgnoreQueryFilters()
            .Where(row => row.Id == featureId)
            .Select(row => row.CustomAttributesJson)
            .SingleAsync();
        return JsonSerializer.Deserialize<Dictionary<string, string>>(json)!;
    }

    private async Task<string> SeedPointTypeAsync()
    {
        var assetType = new AssetType { Id = Guid.NewGuid(), Name = "Shared point " + Guid.NewGuid().ToString("N"), AllowedGeometryType = GeometryType.Point };
        var options = fixture.CreateOptions();
        await using var provider = new PostgresAssetProvider(
            new GeoAssetsDbContext(options), options, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System);
        provider.AddAssetType(assetType);
        return assetType.Id.ToString();
    }

    // ── Applying ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task ApplySharedAsync_ABatchNamingNoOrganization_CreatesASharedFeature_AndRecordsTheBatch()
    {
        var world = NewWorld();
        var id = NewId("shared-new");
        var batch = Batch(Guid.Empty, Upsert(id, world.AssetType, "created"));

        var applied = await NewSut().ApplySharedAsync(batch, CancellationToken.None);

        applied.BatchId.Should().Be(batch.BatchId);
        applied.OrganizationId.Should().Be(Guid.Empty);
        applied.AppliedItems.Should().ContainSingle().Which.FeatureId.Should().Be(id);
        (await _harness.RowAsync(id)).Should().Be(new QueryRowSnapshot("created", Guid.Empty));
        (await RecordsAsync(batch.BatchId)).Should().Be(1);
    }

    [Fact]
    public async Task ApplySharedAsync_ABatchNamingAnOrganization_IsStillAppliedToTheSharedCatalog()
    {
        var world = NewWorld();
        var id = NewId("shared-named");
        var batch = Batch(world.Org, Upsert(id, world.AssetType, "created"));

        var applied = await NewSut().ApplySharedAsync(batch, CancellationToken.None);

        applied.OrganizationId.Should().Be(Guid.Empty, "the batch is the shared catalog's whatever organization it names");
        (await _harness.RowAsync(id)).Should().Be(new QueryRowSnapshot("created", Guid.Empty));
        (await RecordsAsync(batch.BatchId)).Should().Be(1);
    }

    [Fact]
    public async Task ApplySharedAsync_PatchesAnExistingSharedFeature_WhichStaysShared()
    {
        var world = NewWorld();
        var shared = Feature(world, NewId("shared-old"), Guid.Empty, 0);
        await _harness.SeedAsync(shared);

        await NewSut().ApplySharedAsync(Batch(Guid.Empty, SetAttributes(shared.Id, ("status", "energized"))), CancellationToken.None);

        (await AttributesAsync(shared.Id)).Should().Contain("status", "energized").And.Contain("plate", $"P-{shared.Id}");
        (await _harness.RowAsync(shared.Id))!.OrganizationId.Should().Be(Guid.Empty);
    }

    [Fact]
    public async Task ApplySharedAsync_AnOrganizationsFeature_IsNotFound_AndNothingIsWritten()
    {
        var world = NewWorld();
        var owned = Feature(world, NewId("owned"), world.Org, 0);
        await _harness.SeedAsync(owned);
        var batch = Batch(Guid.Empty, SetAttributes(owned.Id, ("status", "energized")));

        var act = () => NewSut().ApplySharedAsync(batch, CancellationToken.None);

        await act.Should().ThrowAsync<KeyNotFoundException>("the shared catalog holds no organization's feature");
        (await AttributesAsync(owned.Id)).Should().NotContainKey("status");
        (await RecordsAsync(batch.BatchId)).Should().Be(0);
    }

    // ── All or nothing ────────────────────────────────────────────────────────

    [Fact]
    public async Task ApplySharedAsync_AMissingFeatureMidBatch_RollsBackTheUpsertBeforeIt_AndRecordsNothing()
    {
        var world = NewWorld();
        var id = NewId("shared-rollback");
        var batch = Batch(Guid.Empty, Upsert(id, world.AssetType, "created"), SetAttributes(NewId("missing"), ("status", "energized")));

        var act = () => NewSut().ApplySharedAsync(batch, CancellationToken.None);

        await act.Should().ThrowAsync<AssetMutationFeatureNotFoundException>();
        (await _harness.RowAsync(id)).Should().BeNull("the upsert went through the batch's transaction, which rolled back");
        (await RecordsAsync(batch.BatchId)).Should().Be(0, "a batch that failed is not recorded, so its retry applies it");
    }

    [Fact]
    public async Task ApplySharedAsync_AGeometryItsAssetTypeRefusesMidBatch_RollsBackTheWholeBatch()
    {
        var pointType = await SeedPointTypeAsync();
        var a = NewId("shared-valid");
        var b = NewId("shared-line");
        var line = AssetGeometrySnapshot.LineString([[-38.5, -12.9], [-38.4, -12.8]]);
        var batch = Batch(Guid.Empty, Upsert(a, pointType, "valid"), Upsert(b, pointType, "a line on a point type", line));

        var act = () => NewSut().ApplySharedAsync(batch, CancellationToken.None);

        await act.Should().ThrowAsync<GeoFeatureGeometryMismatchException>();
        (await _harness.RowAsync(a)).Should().BeNull();
        (await _harness.RowAsync(b)).Should().BeNull();
        (await RecordsAsync(batch.BatchId)).Should().Be(0);
    }

    [Fact]
    public async Task ApplySharedAsync_AFailedBatchSentAgainOnceFixed_IsAppliedWhole()
    {
        var world = NewWorld();
        var id = NewId("shared-retry");
        var failing = Batch(Guid.Empty, Upsert(id, world.AssetType, "created"), SetAttributes(NewId("missing"), ("status", "x")));
        var sut = NewSut();
        await sut.Invoking(s => s.ApplySharedAsync(failing, CancellationToken.None)).Should().ThrowAsync<KeyNotFoundException>();

        var fixedBatch = failing with { Mutations = [Upsert(id, world.AssetType, "created")] };
        var applied = await sut.ApplySharedAsync(fixedBatch, CancellationToken.None);

        applied.AppliedItems.Should().ContainSingle();
        (await _harness.RowAsync(id)).Should().Be(new QueryRowSnapshot("created", Guid.Empty));
        (await RecordsAsync(failing.BatchId)).Should().Be(1);
    }

    // ── Idempotency ───────────────────────────────────────────────────────────

    [Fact]
    public async Task ApplySharedAsync_TheSameBatchDeliveredAgain_AnswersTheRecordedResult_AndWritesNothing()
    {
        var world = NewWorld();
        var id = NewId("shared-replay");
        var batch = Batch(Guid.Empty, Upsert(id, world.AssetType, "created"));
        var clock = new SettableClock(FirstDelivery);
        var sut = NewSut(clock);
        var first = await sut.ApplySharedAsync(batch, CancellationToken.None);
        await _harness.RenameDirectAsync(id, "renamed after the first delivery");

        clock.Now = FirstDelivery.AddHours(1);
        var second = await sut.ApplySharedAsync(batch, CancellationToken.None);

        second.AppliedAtUtc.Should().Be(first.AppliedAtUtc);
        second.OrganizationId.Should().Be(Guid.Empty);
        second.AppliedItems.Should().BeEquivalentTo(first.AppliedItems, options => options.WithStrictOrdering());
        (await _harness.RowAsync(id)).Should().Be(new QueryRowSnapshot("renamed after the first delivery", Guid.Empty));
        (await RecordsAsync(batch.BatchId)).Should().Be(1);
    }

    // ── Guards ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ApplyAsync_ABatchNamingNoOrganization_IsStillRefused()
    {
        var world = NewWorld();
        var id = NewId("saga-shared");
        var batch = Batch(Guid.Empty, Upsert(id, world.AssetType, "refused"));

        var act = () => NewSut().ApplyAsync(batch, CancellationToken.None);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.ParamName.Should().Be("batch");
        (await _harness.RowAsync(id)).Should().BeNull();
        (await RecordsAsync(batch.BatchId)).Should().Be(0);
    }

    [Fact]
    public Task ApplySharedAsync_NullBatch_Throws()
    {
        var act = () => NewSut().ApplySharedAsync(null!, CancellationToken.None);

        return act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task ApplySharedAsync_ACancelledToken_ThrowsBeforeTouchingTheDatabase()
    {
        var world = NewWorld();
        var id = NewId("shared-cancelled");
        var batch = Batch(Guid.Empty, Upsert(id, world.AssetType, "cancelled"));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => NewSut().ApplySharedAsync(batch, cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        (await _harness.RowAsync(id)).Should().BeNull();
        (await RecordsAsync(batch.BatchId)).Should().Be(0);
    }

    private sealed class SettableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
