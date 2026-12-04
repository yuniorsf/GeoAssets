using FluentAssertions;
using GeoAssets.Core.FeatureImport;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Models;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Xunit;
using static GeoAssets.Server.Tests.FeatureCaches.FeatureCacheDatabase;
using static GeoAssets.Server.Tests.FeatureCaches.FeatureCacheReplicaPair;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// XD01-508 end to end, the writes of many features: an organization's and the shared catalog's mutation batches, a bulk
/// import's completion (merged and replacing its scope) and a write too large to name its ids (a bulk add past the payload
/// limit, a load, a clear) made on replica A are read so on replica B — an organization cached whole or served from
/// PostgreSQL — within <see cref="FeatureCacheReplica.Bound"/>; a batch that rolls back, or was already applied, is never
/// announced and changes nothing on B.
/// </summary>
[Collection(FeatureCacheCollection.Name)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class FeatureCacheReplicaBatchTests : IClassFixture<ClassDatabases<FeatureCacheReplicaBatchTests>>
{
    private static readonly Lazy<Task<string>> Database = new(() => CreateAsync(ClassDatabases<FeatureCacheReplicaBatchTests>.Databases));

    // ── Mutation batches ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(CachedWhole)]
    [InlineData(StoreServed)]
    public async Task AnOrganizationsBatchOnA_IsReadOnB(string kind)
    {
        var existing = NewId("b-old");
        await using var pair = await StartAsync(await Database.Value, kind, scope => [Feature(existing, scope)]);
        pair.Reader.GetById(existing)!.Properties.CustomAttributes.Should().NotContainKey("status");
        var created = NewId("b-new");

        await pair.A.Applier.ApplyAsync(Batch(pair.Scope, Upsert(created), SetStatus(existing, "energized")), CancellationToken.None);
        var heard = await pair.B.AppliedFromAsync(pair.A);

        heard.FeatureIds.Should().BeEquivalentTo([created, existing]);
        pair.Reader.GetById(created).Should().NotBeNull();
        pair.Reader.GetById(existing)!.Properties.CustomAttributes.Should().Contain("status", "energized");
    }

    [Fact]
    public async Task ASharedBatchOnA_IsReadOnB()
    {
        var existing = NewId("sb-old");
        await using var pair = await StartAsync(await Database.Value, SharedScope, scope => [Feature(existing, scope)]);
        pair.Reader.GetById(existing).Should().NotBeNull();
        var created = NewId("sb-new");

        await pair.A.Applier.ApplySharedAsync(Batch(Guid.Empty, Upsert(created), SetStatus(existing, "energized")), CancellationToken.None);
        var heard = await pair.B.AppliedFromAsync(pair.A);

        heard.OrganizationId.Should().Be(Guid.Empty);
        pair.Reader.GetById(created).Should().NotBeNull();
        pair.Reader.GetById(existing)!.Properties.CustomAttributes.Should().Contain("status", "energized");
    }

    [Fact]
    public async Task ARolledBackBatch_IsNeverAnnounced_AndChangesNothingOnB()
    {
        var existing = NewId("rb-old");
        await using var pair = await StartAsync(await Database.Value, CachedWhole, scope => [Feature(existing, scope)]);
        var before = pair.Reader.GetById(existing);
        var created = NewId("rb-new");

        var act = () => pair.A.Applier.ApplyAsync(
            Batch(pair.Scope, Upsert(created), SetStatus(existing, "energized"), SetStatus(NewId("missing"), "x")), CancellationToken.None);

        await act.Should().ThrowAsync<KeyNotFoundException>();
        (await pair.B.AppliedBeforeSentinelAsync()).Should().NotContain(a => a.Origin == pair.A.Origin);
        pair.B.Refreshes.CountOf(RecordingFeatureCacheRefresh.Features).Should().Be(1, "the sentinel's only");
        pair.Reader.GetById(created).Should().BeNull();
        pair.Reader.GetById(existing).Should().BeSameAs(before);
    }

    [Fact]
    public async Task ABatchAlreadyApplied_IsNotAnnouncedAgain()
    {
        await using var pair = await StartAsync(await Database.Value, CachedWhole, _ => []);
        var batch = Batch(pair.Scope, Upsert(NewId("replay")));
        await pair.A.Applier.ApplyAsync(batch, CancellationToken.None);
        await pair.B.AppliedFromAsync(pair.A);

        await pair.A.Applier.ApplyAsync(batch, CancellationToken.None);

        (await pair.B.AppliedBeforeSentinelAsync()).Should().NotContain(a => a.Origin == pair.A.Origin);
    }

    // ── Bulk imports ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(CachedWhole)]
    [InlineData(StoreServed)]
    public async Task AnImportsCompletionOnA_IsReadOnB_MergedAndReplacingItsScope(string kind)
    {
        var database = await Database.Value;
        var type = await NewPointTypeAsync(database);
        await using var pair = await StartAsync(database, kind, scope => [Feature(NewId("imp-seed"), scope)]);
        var first = Typed(Feature(NewId("imp-first"), pair.Scope), type);
        var second = Typed(Feature(NewId("imp-second"), pair.Scope), type);

        await pair.A.Importer.ImportChunkAsync(new FeatureImportChunkRequest(pair.Scope, "import-1", "scope-1", [first]), CancellationToken.None);
        await pair.A.Importer.CompleteAsync(new FeatureImportCompletion(pair.Scope, "import-1", "scope-1", FeatureImportCompletionMode.Merge), CancellationToken.None);
        (await pair.B.AppliedFromAsync(pair.A)).Extent.Should().Be(FeatureWriteExtent.Scope);
        pair.Reader.GetById(first.Id).Should().NotBeNull();

        await pair.A.Importer.ImportChunkAsync(new FeatureImportChunkRequest(pair.Scope, "import-2", "scope-1", [second]), CancellationToken.None);
        await pair.A.Importer.CompleteAsync(new FeatureImportCompletion(pair.Scope, "import-2", "scope-1", FeatureImportCompletionMode.ReplaceScope), CancellationToken.None);
        (await pair.B.AppliedFromAsync(pair.A)).Extent.Should().Be(FeatureWriteExtent.Scope);

        pair.Reader.GetById(second.Id).Should().NotBeNull();
        pair.Reader.GetById(first.Id).Should().BeNull("the replacing import removed it, and B re-read the scope");
        pair.B.Catalogs.IsQueryBacked(pair.Scope).Should().Be(string.Equals(kind, StoreServed, StringComparison.Ordinal));
    }

    // ── Writes too large to name ──────────────────────────────────────────────

    [Fact]
    public async Task ABulkAddPastThePayloadLimit_IsReloadedWholeOnB()
    {
        await using var pair = await StartAsync(await Database.Value, SharedScope, _ => []);
        var features = Enumerable.Range(0, 250).Select(i => Feature(NewId("bulk"), Guid.Empty, -38.5 + (i * 1e-4))).ToList();

        pair.Writer.AddRange(features);
        var heard = await pair.B.AppliedFromAsync(pair.A);

        heard.Extent.Should().Be(FeatureWriteExtent.Scope);
        heard.OrganizationId.Should().Be(Guid.Empty);
        features.Should().AllSatisfy(f => pair.Reader.GetById(f.Id).Should().NotBeNull());
    }

    [Theory]
    [InlineData(CachedWhole)]
    [InlineData(StoreServed)]
    public async Task ALoadAndAClearOnA_AreReloadedWholeOnB(string kind)
    {
        var old = NewId("load-old");
        await using var pair = await StartAsync(await Database.Value, kind, scope => [Feature(old, scope)]);
        pair.Reader.GetById(old).Should().NotBeNull();
        var loaded = new[] { Feature(NewId("load-1"), pair.Scope), Feature(NewId("load-2"), pair.Scope) };

        pair.Writer.LoadAll(loaded);
        (await pair.B.AppliedFromAsync(pair.A)).Extent.Should().Be(FeatureWriteExtent.Scope);
        pair.Reader.GetById(old).Should().BeNull();
        loaded.Should().AllSatisfy(f => pair.Reader.GetById(f.Id).Should().NotBeNull());

        pair.Writer.Clear();
        (await pair.B.AppliedFromAsync(pair.A)).Extent.Should().Be(FeatureWriteExtent.Scope);
        loaded.Should().AllSatisfy(f => pair.Reader.GetById(f.Id).Should().BeNull());
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static GeoFeature Typed(GeoFeature feature, string assetTypeId)
    {
        feature.Properties.AssetTypeId = assetTypeId;
        return feature;
    }

    private static AssetFeatureMutationItem Upsert(string featureId) => new(
        FeatureId: featureId,
        MutationKind: AssetMutationKind.UpsertFeature,
        Name: "created by a batch",
        AssetTypeId: "replica-pole",
        Description: string.Empty,
        LayerId: string.Empty,
        Geometry: AssetGeometrySnapshot.Point(-38.5, -12.9),
        TopologyEdges: [],
        CustomAttributes: new Dictionary<string, string>(StringComparer.Ordinal));

    private static AssetFeatureMutationItem SetStatus(string featureId, string status) => new(
        FeatureId: featureId,
        MutationKind: AssetMutationKind.UpdateAttributes,
        Name: string.Empty,
        AssetTypeId: string.Empty,
        Description: string.Empty,
        LayerId: string.Empty,
        Geometry: null,
        TopologyEdges: [],
        CustomAttributes: new Dictionary<string, string>(StringComparer.Ordinal) { ["status"] = status });

    private static AssetMutationBatchRequestedEvent Batch(Guid organizationId, params AssetFeatureMutationItem[] mutations) =>
        AssetMutationBatchRequestedEvent.Create(
            catalogInstanceId: "default",
            organizationId: organizationId,
            requestedByService: "tests",
            performedByUserId: "operator-1",
            mutations: mutations,
            timeProvider: TimeProvider.System,
            batchId: Guid.NewGuid(),
            sourceOrderId: null,
            correlationId: "replica-batch");
}
