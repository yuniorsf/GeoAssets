using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Classification;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using GeoAssets.Server.Tests.FeatureImport;
using GeoAssets.Server.Tests.MembershipOrganization;
using Xunit;

namespace GeoAssets.Server.Tests.Classification;

/// <summary>
/// XD01-502 on the real kernel host (postgres-spatial, <see cref="MembershipOrganizationHost"/>):
/// <c>POST /api/geoassets/asset-types/{assetTypeId}/classify</c> is served by the module's PostGIS
/// <see cref="IAttributeClassificationQuery"/> over the caller's organization — the organization's features written
/// through <c>POST /mutation-batches</c> classified by value and by range, another organization's caller counting none of
/// them, and a numeric method over a field that is not numeric refused as <c>classification.non-numeric</c>.
/// </summary>
[Collection(MembershipOrganizationHost.CollectionName)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class AttributeClassificationKernelTests
{
    private const double Lon = -38.4812;
    private const double Lat = -12.9377;

    private static readonly JsonSerializerOptions Json = GeoJsonSerializer.CompactOptions;

    [Fact]
    public async Task TheCallersFeatures_AreClassifiedByValueAndByRange_InTheDatabase()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var (caller, assetType) = await SeedAsync(host, ("1", "on"), ("2", "on"), ("3", "off"), ("10", "on"));

        using (var unique = await ClassifyAsync(host, caller, assetType, """{"field":"status","method":"uniqueValues"}"""))
        {
            var body = await unique.Content.ReadAsStringAsync();
            unique.StatusCode.Should().Be(HttpStatusCode.OK, body);
            var result = JsonSerializer.Deserialize<AttributeClassification>(body, Json)!;
            result.AssetTypeId.Should().Be(assetType);
            result.TotalCount.Should().Be(4);
            result.Classes.Should().Equal(AttributeClass.Category("on", 3), AttributeClass.Category("off", 1));
        }

        using (var ranges = await ClassifyAsync(host, caller, assetType, """{"field":"height","method":"equalInterval","classes":3}"""))
        {
            var body = await ranges.Content.ReadAsStringAsync();
            ranges.StatusCode.Should().Be(HttpStatusCode.OK, body);
            var result = JsonSerializer.Deserialize<AttributeClassification>(body, Json)!;
            result.Method.Should().Be(AttributeClassificationMethod.EqualInterval);
            result.Classes.Should().Equal(AttributeClass.Range(1, 4, 3), AttributeClass.Range(4, 7, 0), AttributeClass.Range(7, 10, 1));
        }
    }

    [Fact]
    public async Task AnotherOrganizationsCaller_CountsNoneOfTheFeatures()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var (_, assetType) = await SeedAsync(host, ("1", "on"), ("2", "off"));
        var stranger = Caller(Guid.NewGuid());

        using var response = await ClassifyAsync(host, stranger, assetType, """{"field":"status","method":"uniqueValues"}""");

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var result = JsonSerializer.Deserialize<AttributeClassification>(body, Json)!;
        result.TotalCount.Should().Be(0);
        result.Classes.Should().BeEmpty();
    }

    [Fact]
    public async Task ANumericMethodOverAFieldThatIsNotNumeric_Is400NonNumeric()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var (caller, assetType) = await SeedAsync(host, ("1", "on"), ("2", "off"));

        using var response = await ClassifyAsync(host, caller, assetType, """{"field":"status","method":"quantiles"}""");

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("code").GetString().Should().Be(AttributeClassificationRequests.NonNumericProblemCode);
        problem.RootElement.GetProperty("nonNumericCount").GetInt64().Should().Be(2);
        problem.RootElement.GetProperty("totalCount").GetInt64().Should().Be(2);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string Caller(Guid organization)
    {
        var caller = "classify-" + Guid.NewGuid().ToString("N");
        MembershipAuthorizationService.Users[caller] = (organization, true);
        return caller;
    }

    /// <summary>A fresh organization's point type with one feature per (<c>height</c>, <c>status</c>), and a member of it.</summary>
    private static async Task<(string Caller, string AssetTypeId)> SeedAsync(
        MembershipOrganizationHostContext host, params (string Height, string Status)[] features)
    {
        var organization = Guid.NewGuid();
        var assetType = await FeatureImportDatabase.SeedAssetTypeAsync(host.ConnectionString, organization, GeometryType.Point);
        var caller = Caller(organization);
        var batch = new AssetMutationBatchRequestedEvent(
            BatchId: Guid.NewGuid(),
            CatalogInstanceId: "primary",
            OrganizationId: Guid.Empty,
            RequestedByService: "classification-tests",
            PerformedByUserId: "classification-user",
            SourceOrderId: null,
            SourceOrderTypeId: null,
            ScopeId: null,
            Mutations: [.. features.Select(f => new AssetFeatureMutationItem(
                Guid.NewGuid().ToString(), AssetMutationKind.UpsertFeature, "pole", assetType, string.Empty, string.Empty,
                AssetGeometrySnapshot.Point(Lon, Lat), [],
                new Dictionary<string, string>(StringComparer.Ordinal) { ["height"] = f.Height, ["status"] = f.Status }))],
            RequestedAtUtc: new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/geoassets/mutation-batches", UriKind.Relative))
        {
            Content = JsonContent.Create(batch, options: Json),
        };
        request.Headers.Add(MembershipAuthenticationHandler.CallerHeader, caller);
        using var applied = await host.Client.SendAsync(request);
        applied.StatusCode.Should().Be(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        return (caller, assetType);
    }

    private static async Task<HttpResponseMessage> ClassifyAsync(
        MembershipOrganizationHostContext host, string caller, string assetType, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/geoassets/asset-types/{assetType}/classify", UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(MembershipAuthenticationHandler.CallerHeader, caller);
        return await host.Client.SendAsync(request);
    }
}
