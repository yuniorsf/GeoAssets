using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using GeoAssets.Server.Tests.FeatureImport;
using GeoAssets.Server.Tests.MembershipOrganization;
using Npgsql;
using Xunit;

namespace GeoAssets.Server.Tests.MutationBatches;

/// <summary>
/// XD01-507 on the real kernel host (postgres-spatial, <see cref="MembershipOrganizationHost"/> with
/// <c>GeoAssets:Tenancy:OrganizationFromMembership</c> on): a <c>POST /api/geoassets/mutation-batches</c> batch of the
/// shared catalog — a caller without an organization whose batch names none, or a service caller whose batch names none —
/// is applied whole or not at all, like an organization's (XD01-500): the PostgreSQL applier, the batch record in the same
/// transaction, the shared catalog's cached copies of the batch's features re-read after the commit, so the caller's and
/// every organization member's reads serve it right away.
/// </summary>
[Collection(MembershipOrganizationHost.CollectionName)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class SharedMutationBatchEndpointTests
{
    private const string MutationBatches = "/api/geoassets/mutation-batches";
    private const string Features = "/api/geoassets/features";
    private const double Lon = -38.4705;
    private const double Lat = -12.9281;

    private static readonly JsonSerializerOptions Json = GeoJsonSerializer.CompactOptions;
    private static readonly string TooLong = new('x', GeoFeatureIdentifiers.MaxLength + 1);

    // ── All or nothing ────────────────────────────────────────────────────────

    [Fact]
    public async Task MissingFeatureMidBatch_Is404FeatureNotFound_NothingApplied_AndTheFixedBatchThenAppliesWhole()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var caller = Caller(organizationId: null);
        var a = NewId();
        var batchId = Guid.NewGuid();

        using (var refused = await PostAsync(host, caller, Batch(batchId,
            Upsert(a, SharedType(), "created"), PatchAttributes(NewId(), ("status", "energized")))))
        {
            await ShouldBeRejectedAsync(refused, HttpStatusCode.NotFound, AssetMutationBatchRejectionCodes.FeatureNotFound);
        }

        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a)).Should().BeNull();
        (await RecordedBatchesAsync(host, batchId)).Should().Be(0, "a refused batch is not recorded, so its BatchId can be sent again");
        (await ReadStatusAsync(host, caller, a)).Should().Be(HttpStatusCode.NotFound);

        var applied = await ApplyAsync(host, caller, Batch(batchId, Upsert(a, SharedType(), "created")));

        applied.BatchId.Should().Be(batchId);
        applied.OrganizationId.Should().Be(Guid.Empty);
        applied.AppliedItems.Select(i => i.FeatureId).Should().Equal(a);
        var row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a);
        row!.Name.Should().Be("created");
        row.OrganizationId.Should().Be(Guid.Empty);
        (await RecordedBatchesAsync(host, batchId)).Should().Be(1);
        (await ReadNameAsync(host, caller, a)).Should().Be("created");
    }

    [Fact]
    public async Task GeometryViolatingItsAssetTypeMidBatch_Is400ValidationFailed_AndNothingIsWritten()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var pointType = await FeatureImportDatabase.SeedAssetTypeAsync(host.ConnectionString, Guid.Empty, GeometryType.Point);
        var a = NewId();
        var b = NewId();
        var batchId = Guid.NewGuid();
        var line = AssetGeometrySnapshot.LineString([[Lon, Lat], [Lon + 0.001, Lat + 0.001]]);

        using var refused = await PostAsync(host, Caller(organizationId: null), Batch(batchId,
            Upsert(a, pointType, "valid"), Upsert(b, pointType, "a line on a point type", line)));

        await ShouldBeRejectedAsync(refused, HttpStatusCode.BadRequest, AssetMutationBatchRejectionCodes.ValidationFailed);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a)).Should().BeNull();
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, b)).Should().BeNull();
        (await RecordedBatchesAsync(host, batchId)).Should().Be(0);
    }

    [Fact]
    public async Task IdOverTheMaximumMidBatch_Is400InvalidId_AndTheEarlierUpsertIsNotWritten()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var a = NewId();
        var batchId = Guid.NewGuid();

        using var refused = await PostAsync(host, Caller(organizationId: null), Batch(batchId,
            Upsert(a, SharedType(), "valid"), Upsert(TooLong, SharedType(), "refused")));

        var body = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        using (var problem = JsonDocument.Parse(body))
        {
            problem.RootElement.GetProperty("code").GetString().Should().Be(FeatureIdentifierTranslationExtensions.ProblemCode);
            problem.RootElement.GetProperty("field").GetString().Should().Be("id");
        }

        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a)).Should().BeNull();
        (await RecordedBatchesAsync(host, batchId)).Should().Be(0);
    }

    [Fact]
    public async Task PatchOfAnOrganizationsFeature_Is404FeatureNotFound_AndTheOrganizationsFeatureIsUnchanged()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var (_, member, assetType) = await MemberAsync(host);
        var owned = NewId();
        await ApplyAsync(host, member, Batch(Guid.NewGuid(), Upsert(owned, assetType, "owned")));
        var batchId = Guid.NewGuid();

        using var refused = await PostAsync(host, Caller(organizationId: null),
            Batch(batchId, PatchAttributes(owned, ("status", "energized"))));

        await ShouldBeRejectedAsync(refused, HttpStatusCode.NotFound, AssetMutationBatchRejectionCodes.FeatureNotFound);
        (await FeatureImportDatabase.GetAttributeRowsAsync(host.ConnectionString, owned)).Should().NotContainKey("status");
        (await RecordedBatchesAsync(host, batchId)).Should().Be(0);
    }

    // ── Idempotency ───────────────────────────────────────────────────────────

    [Fact]
    public async Task AppliedBatchPostedAgain_AnswersTheRecordedResult_AndIsNotAppliedTwice()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var caller = Caller(organizationId: null);
        var a = NewId();
        var b = NewId();
        var batchId = Guid.NewGuid();
        var batch = Batch(batchId, Upsert(a, SharedType(), "first"), Upsert(b, SharedType(), "target"), AddEdge(a, b));

        var first = await ApplyAsync(host, caller, batch);
        await ApplyAsync(host, caller, Batch(Guid.NewGuid(), Upsert(a, SharedType(), "changed since")));
        var replayed = await ApplyAsync(host, caller, batch);

        replayed.BatchId.Should().Be(first.BatchId);
        replayed.OrganizationId.Should().Be(Guid.Empty);
        replayed.AppliedItems.Should().BeEquivalentTo(first.AppliedItems, options => options.WithStrictOrdering());
        replayed.AppliedAtUtc.Should().BeCloseTo(first.AppliedAtUtc, TimeSpan.FromMilliseconds(1));
        (await RecordedBatchesAsync(host, batchId)).Should().Be(1);
        var row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a);
        row!.Name.Should().Be("changed since", "the replay answered the recorded result without upserting again");
        using var topology = JsonDocument.Parse(row.TopologyJson);
        topology.RootElement.GetArrayLength().Should().Be(1);
        (await ReadNameAsync(host, caller, a)).Should().Be("changed since");
    }

    // ── Fresh reads ───────────────────────────────────────────────────────────

    [Fact]
    public async Task SharedBatch_IsServedByTheCallersAndAnOrganizationMembersReads_RightAway()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var caller = Caller(organizationId: null);
        var (_, member, _) = await MemberAsync(host);
        var a = NewId();

        await ApplyAsync(host, caller, Batch(Guid.NewGuid(), Upsert(a, SharedType(), "before")));
        (await ReadNameAsync(host, caller, a)).Should().Be("before");
        (await ReadNameAsync(host, member, a)).Should().Be("before", "a member reads the shared feature through its catalog's shared side");

        await ApplyAsync(host, caller, Batch(Guid.NewGuid(), Upsert(a, SharedType(), "after"), PatchAttributes(a, ("status", "energized"))));

        foreach (var reader in new[] { caller, member })
        {
            var feature = await ReadAsync(host, reader, a);
            feature.Properties.Name.Should().Be("after");
            feature.Properties.CustomAttributes.Should().Contain("status", "energized");
        }
    }

    [Fact]
    public async Task DecommissionedSharedFeature_Is404ForTheCallerAndAnOrganizationMember_RightAway()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var caller = Caller(organizationId: null);
        var (_, member, _) = await MemberAsync(host);
        var a = NewId();
        await ApplyAsync(host, caller, Batch(Guid.NewGuid(), Upsert(a, SharedType(), "doomed")));
        (await ReadNameAsync(host, member, a)).Should().Be("doomed");

        await ApplyAsync(host, caller, Batch(Guid.NewGuid(), Decommission(a)));

        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a)).Should().BeNull();
        (await ReadStatusAsync(host, caller, a)).Should().Be(HttpStatusCode.NotFound);
        (await ReadStatusAsync(host, member, a)).Should().Be(HttpStatusCode.NotFound);
    }

    // ── Service callers ───────────────────────────────────────────────────────

    [Fact]
    public async Task ServiceCaller_BatchNamingNoOrganization_IsAppliedToTheSharedCatalog()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var a = NewId();

        using var response = await PostAsync(host, Caller(organizationId: null),
            Batch(Guid.NewGuid(), Upsert(a, SharedType(), "from a service")), roles: FeatureImportRequests.ServiceCaller);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadFromJsonAsync<AssetBatchAppliedEvent>(Json))!.OrganizationId.Should().Be(Guid.Empty);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a))!.OrganizationId.Should().Be(Guid.Empty);
        (await ReadNameAsync(host, Caller(organizationId: null), a)).Should().Be("from a service");
    }

    [Fact]
    public async Task ServiceCaller_BatchNamingNoOrganization_MissingFeatureMidBatch_Is404_AndNothingIsWritten()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var a = NewId();
        var batchId = Guid.NewGuid();

        using var refused = await PostAsync(host, Caller(organizationId: null),
            Batch(batchId, Upsert(a, SharedType(), "created"), PatchAttributes(NewId(), ("status", "energized"))),
            roles: FeatureImportRequests.ServiceCaller);

        await ShouldBeRejectedAsync(refused, HttpStatusCode.NotFound, AssetMutationBatchRejectionCodes.FeatureNotFound);
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, a)).Should().BeNull();
        (await RecordedBatchesAsync(host, batchId)).Should().Be(0);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string NewId() => Guid.NewGuid().ToString();

    /// <summary>An asset type id no asset type has: unrestricted, so the upsert is valid whatever its geometry.</summary>
    private static string SharedType() => Guid.NewGuid().ToString();

    private static string Caller(Guid? organizationId)
    {
        var caller = "shared-batch-" + Guid.NewGuid().ToString("N");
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

    private static AssetMutationBatchRequestedEvent Batch(Guid batchId, params AssetFeatureMutationItem[] mutations) =>
        new(
            BatchId: batchId,
            CatalogInstanceId: "primary",
            OrganizationId: Guid.Empty,
            RequestedByService: "shared-batch-tests",
            PerformedByUserId: "shared-batch-user",
            SourceOrderId: null,
            SourceOrderTypeId: null,
            ScopeId: null,
            Mutations: mutations,
            RequestedAtUtc: new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    private static AssetFeatureMutationItem Upsert(string id, string assetTypeId, string name, AssetGeometrySnapshot? geometry = null) =>
        new(id, AssetMutationKind.UpsertFeature, name, assetTypeId, string.Empty, string.Empty,
            geometry ?? AssetGeometrySnapshot.Point(Lon, Lat), [], new Dictionary<string, string>(StringComparer.Ordinal));

    private static AssetFeatureMutationItem PatchAttributes(string id, params (string Key, string Value)[] attributes) =>
        new(id, AssetMutationKind.UpdateAttributes, string.Empty, string.Empty, string.Empty, string.Empty, null, [],
            attributes.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal));

    private static AssetFeatureMutationItem AddEdge(string id, string target) =>
        new(id, AssetMutationKind.AddTopologyEdge, string.Empty, string.Empty, string.Empty, string.Empty, null,
            [new TopoEdgeSnapshot(target, "connected-to")], new Dictionary<string, string>(StringComparer.Ordinal));

    private static AssetFeatureMutationItem Decommission(string id) =>
        new(id, AssetMutationKind.Decommission, string.Empty, string.Empty, string.Empty, string.Empty, null, [],
            new Dictionary<string, string>(StringComparer.Ordinal));

    private static async Task<HttpResponseMessage> PostAsync(
        MembershipOrganizationHostContext host, string caller, AssetMutationBatchRequestedEvent batch, string? roles = null)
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

    private static async Task<HttpStatusCode> ReadStatusAsync(MembershipOrganizationHostContext host, string caller, string id)
    {
        using var response = await GetFeatureAsync(host, caller, id);
        return response.StatusCode;
    }

    private static async Task<GeoFeature> ReadAsync(MembershipOrganizationHostContext host, string caller, string id)
    {
        using var response = await GetFeatureAsync(host, caller, id);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return GeoJsonSerializer.DeserializeFeature(body)!;
    }

    private static async Task<string> ReadNameAsync(MembershipOrganizationHostContext host, string caller, string id) =>
        (await ReadAsync(host, caller, id)).Properties.Name;

    private static async Task ShouldBeRejectedAsync(HttpResponseMessage response, HttpStatusCode status, string reasonCode)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, body);
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("code").GetString().Should().Be(MutationBatchRequests.RejectedProblemCode);
        problem.RootElement.GetProperty("reasonCode").GetString().Should().Be(reasonCode);
        problem.RootElement.GetProperty("applied").GetBoolean().Should().BeFalse();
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
