using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using GeoAssets.Server.Tests.FeatureImport;
using GeoAssets.Server.Tests.MembershipOrganization;
using Npgsql;
using Xunit;

namespace GeoAssets.Server.Tests.MutationBatches;

/// <summary>
/// XD01-500 on the real kernel host (postgres-spatial, <see cref="MembershipOrganizationHost"/> with
/// <c>GeoAssets:Tenancy:OrganizationFromMembership</c> on): <c>POST /api/geoassets/mutation-batches</c> applies an
/// organization's batch whole or not at all — through the PostgreSQL applier, the batch record in the same transaction,
/// the organization's cached catalog refreshed after the commit — under the caller's own organization (a service caller
/// without one: the batch's), and refuses a business failure as <c>mutation-batch.rejected</c> with its reason code.
/// </summary>
[Collection(MembershipOrganizationHost.CollectionName)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class MutationBatchEndpointTests
{
    private const string MutationBatches = "/api/geoassets/mutation-batches";
    private const string Features = "/api/geoassets/features";
    private const double Lon = -38.4812;
    private const double Lat = -12.9377;

    private static readonly JsonSerializerOptions Json = GeoJsonSerializer.CompactOptions;

    // ── All or nothing ────────────────────────────────────────────────────────

    [Fact]
    public async Task MissingFeatureMidBatch_Is404FeatureNotFound_NothingApplied_AndTheBatchIdIsNotRecorded()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var (organization, caller, assetType) = await MemberAsync(host);
        var a = NewId();
        var batchId = Guid.NewGuid();

        using (var refused = await PostAsync(host, caller, Batch(batchId, Guid.Empty,
            Upsert(a, assetType, "created"), PatchAttributes(NewId(), ("status", "energized")))))
        {
            await ShouldBeRejectedAsync(refused, HttpStatusCode.NotFound, AssetMutationBatchRejectionCodes.FeatureNotFound);
        }

        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a)).Should().BeNull();
        (await RecordedBatchesAsync(host, batchId)).Should().Be(0);
        using (var byId = await GetFeatureAsync(host, caller, a))
        {
            byId.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        using (var applied = await PostAsync(host, caller, Batch(batchId, Guid.Empty, Upsert(a, assetType, "created"))))
        {
            applied.StatusCode.Should().Be(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
            var result = await applied.Content.ReadFromJsonAsync<AssetBatchAppliedEvent>(Json);
            result!.BatchId.Should().Be(batchId);
            result.OrganizationId.Should().Be(organization);
            result.AppliedItems.Select(i => i.FeatureId).Should().Equal(a);
        }

        var row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a);
        row.Should().NotBeNull();
        row!.Name.Should().Be("created");
        row.OrganizationId.Should().Be(organization);
        (await RecordedBatchesAsync(host, batchId)).Should().Be(1);
    }

    [Fact]
    public async Task GeometryViolatingItsAssetTypeMidBatch_Is400ValidationFailed_AndTheEarlierUpsertIsNotWritten()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var (_, caller, pointType) = await MemberAsync(host);
        var a = NewId();
        var b = NewId();
        var line = AssetGeometrySnapshot.LineString([[Lon, Lat], [Lon + 0.001, Lat + 0.001]]);

        using var refused = await PostAsync(host, caller, Batch(Guid.NewGuid(), Guid.Empty,
            Upsert(a, pointType, "valid"), Upsert(b, pointType, "a line on a point type", line)));

        await ShouldBeRejectedAsync(refused, HttpStatusCode.BadRequest, AssetMutationBatchRejectionCodes.ValidationFailed);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a)).Should().BeNull();
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, b)).Should().BeNull();
    }

    [Fact]
    public async Task UnsupportedMutationKindMidBatch_Is400Unsupported_AndTheEarlierUpsertIsNotWritten()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var (_, caller, assetType) = await MemberAsync(host);
        var a = NewId();
        var unspecified = Upsert(NewId(), assetType, "unspecified") with { MutationKind = AssetMutationKind.Unspecified };

        using var refused = await PostAsync(host, caller, Batch(Guid.NewGuid(), Guid.Empty, Upsert(a, assetType, "valid"), unspecified));

        await ShouldBeRejectedAsync(refused, HttpStatusCode.BadRequest, AssetMutationBatchRejectionCodes.Unsupported);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a)).Should().BeNull();
    }

    // The applied event is built after every mutation ran and refuses a blank PerformedByUserId: the mutations that ran
    // before it roll back with the transaction.
    [Fact]
    public async Task BatchRefusedAfterItsMutationsRan_Is400InvalidBatch_AndNothingIsWritten()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var (_, caller, assetType) = await MemberAsync(host);
        var a = NewId();
        var batchId = Guid.NewGuid();

        using var refused = await PostAsync(host, caller,
            Batch(batchId, Guid.Empty, Upsert(a, assetType, "valid")) with { PerformedByUserId = string.Empty });

        await ShouldBeRejectedAsync(refused, HttpStatusCode.BadRequest, AssetMutationBatchRejectionCodes.InvalidBatch);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a)).Should().BeNull();
        (await RecordedBatchesAsync(host, batchId)).Should().Be(0);
    }

    // ── Idempotency ───────────────────────────────────────────────────────────

    [Fact]
    public async Task AppliedBatchPostedAgain_AnswersTheRecordedResult_AndIsNotAppliedTwice()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var (_, caller, assetType) = await MemberAsync(host);
        var a = NewId();
        var b = NewId();
        var batchId = Guid.NewGuid();
        var batch = Batch(batchId, Guid.Empty, Upsert(a, assetType, "first"), Upsert(b, assetType, "target"), AddEdge(a, b));

        var first = await ApplyAsync(host, caller, batch);
        await ApplyAsync(host, caller, Batch(Guid.NewGuid(), Guid.Empty, Upsert(a, assetType, "changed since")));
        var replayed = await ApplyAsync(host, caller, batch);

        replayed.BatchId.Should().Be(first.BatchId);
        replayed.OrganizationId.Should().Be(first.OrganizationId);
        replayed.AppliedItems.Should().BeEquivalentTo(first.AppliedItems, options => options.WithStrictOrdering());
        replayed.AppliedAtUtc.Should().BeCloseTo(first.AppliedAtUtc, TimeSpan.FromMilliseconds(1));
        (await RecordedBatchesAsync(host, batchId)).Should().Be(1);

        var row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a);
        row!.Name.Should().Be("changed since", "the replay answered the recorded result without upserting again");
        using var topology = JsonDocument.Parse(row.TopologyJson);
        topology.RootElement.GetArrayLength().Should().Be(1);
    }

    // ── Organization ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Member_BatchNamingAnotherOrganization_Is403Mismatch_AndNothingIsWrittenAnywhere()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var (organization, caller, _) = await MemberAsync(host);
        var other = Guid.NewGuid();
        var otherType = await FeatureImportDatabase.SeedAssetTypeAsync(host.ConnectionString, other, GeometryType.Point);
        var a = NewId();
        var batchId = Guid.NewGuid();

        using var refused = await PostAsync(host, caller, Batch(batchId, other, Upsert(a, otherType, "elsewhere")));

        await ShouldBeOrganizationMismatchAsync(refused);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a)).Should().BeNull();
        (await FeatureImportDatabase.CountEntitiesAsync(host.ConnectionString, other)).Should().Be(0);
        (await FeatureImportDatabase.CountEntitiesAsync(host.ConnectionString, organization)).Should().Be(0);
        (await RecordedBatchesAsync(host, batchId)).Should().Be(0);
    }

    [Fact]
    public async Task Member_BatchNamingNoOrganization_IsAppliedUnderTheCallersOrganization()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var (organization, caller, assetType) = await MemberAsync(host);
        var a = NewId();

        var applied = await ApplyAsync(host, caller, Batch(Guid.NewGuid(), Guid.Empty, Upsert(a, assetType, "stamped")));

        applied.OrganizationId.Should().Be(organization);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a))!.OrganizationId.Should().Be(organization);
    }

    [Fact]
    public async Task Member_BatchNamingItsOwnOrganization_IsApplied()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var (organization, caller, assetType) = await MemberAsync(host);
        var a = NewId();

        var applied = await ApplyAsync(host, caller, Batch(Guid.NewGuid(), organization, Upsert(a, assetType, "own")));

        applied.OrganizationId.Should().Be(organization);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a))!.OrganizationId.Should().Be(organization);
    }

    [Fact]
    public async Task TokenOrganization_BatchNamingNone_IsAppliedUnderTheTokensOrganization()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var organization = Guid.NewGuid();
        var assetType = await FeatureImportDatabase.SeedAssetTypeAsync(host.ConnectionString, organization, GeometryType.Point);
        var caller = Caller(organizationId: null);
        var a = NewId();

        using var response = await PostAsync(host, caller, Batch(Guid.NewGuid(), Guid.Empty, Upsert(a, assetType, "token")),
            tokenOrganization: organization);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a))!.OrganizationId.Should().Be(organization);
    }

    // ── The organization's cached catalog ─────────────────────────────────────

    [Fact]
    public async Task AppliedBatch_IsServedByTheCallersFeatureReads_RightAway()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var (_, caller, assetType) = await MemberAsync(host);
        var a = NewId();

        await ApplyAsync(host, caller, Batch(Guid.NewGuid(), Guid.Empty, Upsert(a, assetType, "before")));
        (await ReadNameAsync(host, caller, a)).Should().Be("before");

        await ApplyAsync(host, caller, Batch(Guid.NewGuid(), Guid.Empty,
            Upsert(a, assetType, "after"), PatchAttributes(a, ("status", "energized"))));

        using var byId = await GetFeatureAsync(host, caller, a);
        var body = await byId.Content.ReadAsStringAsync();
        byId.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var feature = GeoJsonSerializer.DeserializeFeature(body)!;
        feature.Properties.Name.Should().Be("after");
        feature.Properties.CustomAttributes.Should().Contain("status", "energized");
    }

    // ── Callers without an organization ───────────────────────────────────────

    [Fact]
    public async Task ServiceCaller_WithoutAnOrganization_AppliesUnderTheBatchsOrganization()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var organization = Guid.NewGuid();
        var assetType = await FeatureImportDatabase.SeedAssetTypeAsync(host.ConnectionString, organization, GeometryType.Point);
        var a = NewId();

        using var response = await PostAsync(host, Caller(organizationId: null),
            Batch(Guid.NewGuid(), organization, Upsert(a, assetType, "from FieldService")), roles: FeatureImportRequests.ServiceCaller);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadFromJsonAsync<AssetBatchAppliedEvent>(Json))!.OrganizationId.Should().Be(organization);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a))!.OrganizationId.Should().Be(organization);
        (await ReadNameAsync(host, Caller(organization), a)).Should().Be("from FieldService");
    }

    [Fact]
    public async Task CallerWithoutAnOrganization_NotAServiceCaller_BatchNamingAnOrganization_Is403Mismatch()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var organization = Guid.NewGuid();
        var assetType = await FeatureImportDatabase.SeedAssetTypeAsync(host.ConnectionString, organization, GeometryType.Point);
        var a = NewId();

        using var refused = await PostAsync(host, Caller(organizationId: null),
            Batch(Guid.NewGuid(), organization, Upsert(a, assetType, "not allowed")));

        await ShouldBeOrganizationMismatchAsync(refused);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a)).Should().BeNull();
        (await FeatureImportDatabase.CountEntitiesAsync(host.ConnectionString, organization)).Should().Be(0);
    }

    [Fact]
    public async Task CallerWithoutAnOrganization_BatchNamingNone_IsAppliedToTheSharedCatalog()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var caller = Caller(organizationId: null);
        var a = NewId();

        var applied = await ApplyAsync(host, caller, Batch(Guid.NewGuid(), Guid.Empty, Upsert(a, Guid.NewGuid().ToString(), "shared")));

        applied.OrganizationId.Should().Be(Guid.Empty);
        var row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a);
        row.Should().NotBeNull();
        row!.OrganizationId.Should().Be(Guid.Empty);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string NewId() => Guid.NewGuid().ToString();

    private static string Caller(Guid? organizationId)
    {
        var caller = "mutation-batch-" + Guid.NewGuid().ToString("N");
        MembershipAuthorizationService.Users[caller] = (organizationId, true);
        return caller;
    }

    /// <summary>A fresh organization with a point asset type, and a member of it (by membership, no token organization).</summary>
    private static async Task<(Guid Organization, string Caller, string AssetTypeId)> MemberAsync(MembershipOrganizationHostContext host)
    {
        var organization = Guid.NewGuid();
        var assetType = await FeatureImportDatabase.SeedAssetTypeAsync(host.ConnectionString, organization, GeometryType.Point);
        return (organization, Caller(organization), assetType);
    }

    private static AssetMutationBatchRequestedEvent Batch(Guid batchId, Guid organizationId, params AssetFeatureMutationItem[] mutations) =>
        new(
            BatchId: batchId,
            CatalogInstanceId: "primary",
            OrganizationId: organizationId,
            RequestedByService: "mutation-batch-tests",
            PerformedByUserId: "mutation-batch-user",
            SourceOrderId: null,
            SourceOrderTypeId: null,
            ScopeId: null,
            Mutations: mutations,
            RequestedAtUtc: new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

    private static AssetFeatureMutationItem Upsert(string id, string assetTypeId, string name, AssetGeometrySnapshot? geometry = null) =>
        new(id, AssetMutationKind.UpsertFeature, name, assetTypeId, string.Empty, string.Empty,
            geometry ?? AssetGeometrySnapshot.Point(Lon, Lat), [], new Dictionary<string, string>(StringComparer.Ordinal));

    private static AssetFeatureMutationItem PatchAttributes(string id, params (string Key, string Value)[] attributes) =>
        new(id, AssetMutationKind.UpdateAttributes, string.Empty, string.Empty, string.Empty, string.Empty, null, [],
            attributes.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal));

    private static AssetFeatureMutationItem AddEdge(string id, string target) =>
        new(id, AssetMutationKind.AddTopologyEdge, string.Empty, string.Empty, string.Empty, string.Empty, null,
            [new TopoEdgeSnapshot(target, "connected-to")], new Dictionary<string, string>(StringComparer.Ordinal));

    private static async Task<HttpResponseMessage> PostAsync(
        MembershipOrganizationHostContext host, string caller, AssetMutationBatchRequestedEvent batch,
        string? roles = null, Guid? tokenOrganization = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(MutationBatches, UriKind.Relative))
        {
            Content = JsonContent.Create(batch, options: Json),
        };
        request.Headers.Add(MembershipAuthenticationHandler.CallerHeader, caller);
        if (roles is not null)
        {
            request.Headers.Add(MembershipAuthenticationHandler.RolesHeader, roles);
        }

        if (tokenOrganization is { } organization)
        {
            request.Headers.Add(MembershipAuthenticationHandler.OrganizationHeader, organization.ToString("D"));
        }

        return await host.Client.SendAsync(request);
    }

    private static async Task<AssetBatchAppliedEvent> ApplyAsync(
        MembershipOrganizationHostContext host, string caller, AssetMutationBatchRequestedEvent batch)
    {
        using var response = await PostAsync(host, caller, batch);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<AssetBatchAppliedEvent>(Json))!;
    }

    private static async Task<HttpResponseMessage> GetFeatureAsync(MembershipOrganizationHostContext host, string caller, string id)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"{Features}/{id}", UriKind.Relative));
        request.Headers.Add(MembershipAuthenticationHandler.CallerHeader, caller);
        return await host.Client.SendAsync(request);
    }

    private static async Task<string> ReadNameAsync(MembershipOrganizationHostContext host, string caller, string id)
    {
        using var response = await GetFeatureAsync(host, caller, id);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return GeoJsonSerializer.DeserializeFeature(body)!.Properties.Name;
    }

    private static async Task ShouldBeRejectedAsync(HttpResponseMessage response, HttpStatusCode status, string reasonCode)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, body);
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("code").GetString().Should().Be(MutationBatchRequests.RejectedProblemCode);
        problem.RootElement.GetProperty("reasonCode").GetString().Should().Be(reasonCode);
        problem.RootElement.GetProperty("applied").GetBoolean().Should().BeFalse();
    }

    private static async Task ShouldBeOrganizationMismatchAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("code").GetString().Should().Be(MutationBatchRequests.OrganizationMismatchProblemCode);
    }

    private static async Task<long> RecordedBatchesAsync(MembershipOrganizationHostContext host, Guid batchId)
    {
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""SELECT count(*) FROM applied_mutation_batches WHERE "BatchId" = @id""", connection);
        command.Parameters.AddWithValue("id", batchId);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
