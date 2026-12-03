using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using GeoAssets.Server.Tests.FeatureImport;
using GeoAssets.Server.Tests.MembershipOrganization;
using Xunit;

namespace GeoAssets.Server.Tests.FeatureIdentifiers;

/// <summary>
/// XD01-498 on the real kernel host (postgres-spatial, <see cref="MembershipOrganizationHost"/>, whose authorization
/// permits everything): a feature write whose <c>id</c> or <c>assetTypeId</c> is longer than the <c>varchar(36)</c>
/// columns is <c>400 feature.invalid-id</c> naming the field and <c>maxLength</c> — never a 500 — on every route that
/// writes through the store, and nothing is written. Each test writes as a member of its own organization, so a load
/// touches only that organization's rows.
/// </summary>
[Collection(MembershipOrganizationHost.CollectionName)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class FeatureIdentifierEndpointTests
{
    private const string Features = "/api/geoassets/features";
    private const double Lon = -38.4933;
    private const double Lat = -12.9495;

    private static readonly string TooLong = new('x', GeoFeatureIdentifiers.MaxLength + 1);

    [Fact]
    public async Task Post_AnIdOverTheMaximum_Is400_NamingTheId_AndNothingIsWritten()
    {
        var (host, caller, organization) = await MemberAsync();

        using var response = await SendAsync(host, HttpMethod.Post, Features, caller, Body(Feature(TooLong, organization)));

        await ShouldBeInvalidIdAsync(response, "id");
        (await FeatureImportDatabase.CountEntitiesAsync(host.ConnectionString, organization)).Should().Be(0);
    }

    [Fact]
    public async Task Post_AnAssetTypeIdOverTheMaximum_Is400_NamingTheAssetTypeId_AndNothingIsWritten()
    {
        var (host, caller, organization) = await MemberAsync();
        var id = NewId();

        using var response = await SendAsync(host, HttpMethod.Post, Features, caller, Body(Feature(id, organization, assetTypeId: TooLong)));

        await ShouldBeInvalidIdAsync(response, "assetTypeId");
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id)).Should().BeNull();
    }

    [Fact]
    public async Task Post_AnIdAtTheMaximum_Is201_AndWritten()
    {
        var (host, caller, organization) = await MemberAsync();
        var id = NewId();
        id.Length.Should().Be(GeoFeatureIdentifiers.MaxLength);

        using var response = await SendAsync(host, HttpMethod.Post, Features, caller, Body(Feature(id, organization)));

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id))!.OrganizationId.Should().Be(organization);
    }

    [Fact]
    public async Task Put_AnExistingFeatureWithAnAssetTypeIdOverTheMaximum_Is400_AndTheFeatureIsUnchanged()
    {
        var (host, caller, organization) = await MemberAsync();
        var id = await SeedAsync(host, caller, organization, "stored");

        using var response = await SendAsync(host, HttpMethod.Put, $"{Features}/{id}", caller,
            Body(Feature(id, organization, name: "refused", assetTypeId: TooLong)));

        await ShouldBeInvalidIdAsync(response, "assetTypeId");
        var row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id);
        row!.Name.Should().Be("stored");
        row.AssetTypeId.Should().NotBe(TooLong);
    }

    [Fact]
    public async Task Put_AnIdOverTheMaximumInThePath_Is400_NamingTheId()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var caller = Caller(organizationId: null);

        using var response = await SendAsync(host, HttpMethod.Put, $"{Features}/{TooLong}", caller, Body(Feature(TooLong, Guid.Empty)));

        await ShouldBeInvalidIdAsync(response, "id");
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, TooLong)).Should().BeNull();
    }

    [Fact]
    public async Task Bulk_WithOneBadFeature_Is400_AndNoneIsWritten()
    {
        var (host, caller, organization) = await MemberAsync();
        var good = Feature(NewId(), organization);

        using var response = await SendAsync(host, HttpMethod.Post, $"{Features}/bulk", caller,
            Body([good, Feature(TooLong, organization), Feature(NewId(), organization)]));

        await ShouldBeInvalidIdAsync(response, "id");
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, good.Id)).Should().BeNull();
        (await FeatureImportDatabase.CountEntitiesAsync(host.ConnectionString, organization)).Should().Be(0);
    }

    [Fact]
    public async Task Load_WithOneBadFeature_Is400_AndTheExistingFeaturesAreKept()
    {
        var (host, caller, organization) = await MemberAsync();
        var kept = await SeedAsync(host, caller, organization, "kept");
        var replacement = Feature(NewId(), organization, name: "replacement");

        using var response = await SendAsync(host, HttpMethod.Post, $"{Features}/load", caller,
            Body([replacement, Feature(NewId(), organization, assetTypeId: TooLong)]));

        await ShouldBeInvalidIdAsync(response, "assetTypeId");
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, kept))!.Name.Should().Be("kept");
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, replacement.Id)).Should().BeNull();
        (await FeatureImportDatabase.CountEntitiesAsync(host.ConnectionString, organization)).Should().Be(1);
    }

    [Fact]
    public async Task MutationBatch_UpsertingAnIdOverTheMaximum_Is400_AndNothingIsWritten()
    {
        var (host, caller, organization) = await MemberAsync();
        var batch = AssetMutationBatchRequestedEvent.Create(
            "default", organization, "tests", caller,
            [new AssetFeatureMutationItem(TooLong, AssetMutationKind.UpsertFeature, "refused", "pole", string.Empty, string.Empty, null, [],
                new Dictionary<string, string>(StringComparer.Ordinal))],
            TimeProvider.System);
        using var content = new StringContent(JsonSerializer.Serialize(batch, GeoJsonSerializer.CompactOptions), Encoding.UTF8, "application/json");

        using var response = await SendAsync(host, HttpMethod.Post, "/api/geoassets/mutation-batches", caller, content);

        await ShouldBeInvalidIdAsync(response, "id");
        (await FeatureImportDatabase.CountEntitiesAsync(host.ConnectionString, organization)).Should().Be(0);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string NewId() => Guid.NewGuid().ToString();

    private static string Caller(Guid? organizationId)
    {
        var caller = "feature-id-" + Guid.NewGuid().ToString("N");
        MembershipAuthorizationService.Users[caller] = (organizationId, true);
        return caller;
    }

    /// <summary>The membership-scoped host and a member of a new organization.</summary>
    private static async Task<(MembershipOrganizationHostContext Host, string Caller, Guid Organization)> MemberAsync()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();
        var organization = Guid.NewGuid();
        return (host, Caller(organization), organization);
    }

    private static GeoFeature Feature(string id, Guid organization, string? name = null, string? assetTypeId = null)
    {
        var feature = new GeoFeature
        {
            Id = id,
            Geometry = new GeoPoint(Lon, Lat),
            Properties = new GeoFeatureProperties { Name = name ?? "feature " + id, OrganizationId = organization },
        };
        if (assetTypeId is not null) feature.Properties.AssetTypeId = assetTypeId;
        return feature;
    }

    private static StringContent Body(GeoFeature feature) =>
        new(GeoJsonSerializer.SerializeFeature(feature), Encoding.UTF8, "application/json");

    private static StringContent Body(IReadOnlyList<GeoFeature> features) =>
        new(JsonSerializer.Serialize(features, GeoJsonSerializer.CompactOptions), Encoding.UTF8, "application/json");

    private static async Task<string> SeedAsync(MembershipOrganizationHostContext host, string caller, Guid organization, string name)
    {
        var id = NewId();
        using var created = await SendAsync(host, HttpMethod.Post, Features, caller, Body(Feature(id, organization, name)));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return id;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        MembershipOrganizationHostContext host, HttpMethod method, string url, string caller, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(url, UriKind.Relative)) { Content = content };
        request.Headers.Add(MembershipAuthenticationHandler.CallerHeader, caller);
        return await host.Client.SendAsync(request);
    }

    private static async Task ShouldBeInvalidIdAsync(HttpResponseMessage response, string field)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("code").GetString().Should().Be(FeatureIdentifierTranslationExtensions.ProblemCode);
        document.RootElement.GetProperty("field").GetString().Should().Be(field);
        document.RootElement.GetProperty("maxLength").GetInt32().Should().Be(GeoFeatureIdentifiers.MaxLength);
        document.RootElement.GetProperty("status").GetInt32().Should().Be(400);
        body.Should().NotContain(TooLong, "the problem never echoes the offending value");
    }
}
