using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using GeoAssets.Server.Tests.FeatureImport;
using GeoAssets.Server.Tests.MembershipOrganization;
using Xunit;

namespace GeoAssets.Server.Tests.SiloWrites;

/// <summary>
/// XD01-498 on the kernel host configured as a silo (<see cref="SiloWritesHost"/>): a member's single-feature write whose
/// <c>id</c> or <c>assetTypeId</c> is longer than the store's columns is <c>400 feature.invalid-id</c>, not a 500, and
/// nothing is written to the silo organization.
/// </summary>
[Collection(SiloWritesHost.CollectionName)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class SiloFeatureIdentifierEndpointTests
{
    private const string Features = "/api/geoassets/features";

    private static readonly string TooLong = new('x', GeoFeatureIdentifiers.MaxLength + 1);

    [Fact]
    public async Task Member_PostingAnIdOverTheMaximum_Is400_AndNothingIsWritten()
    {
        var host = await SiloWritesHost.GetAsync();
        var before = await FeatureImportDatabase.CountEntitiesAsync(host.ConnectionString, SiloWritesHost.SiloOrganizationId);

        using var response = await SendAsync(host, HttpMethod.Post, Features, Member(), Body(TooLong));

        await ShouldBeInvalidIdAsync(response, "id");
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, TooLong)).Should().BeNull();
        (await FeatureImportDatabase.CountEntitiesAsync(host.ConnectionString, SiloWritesHost.SiloOrganizationId)).Should().Be(before);
    }

    [Fact]
    public async Task Member_PostingAnAssetTypeIdOverTheMaximum_Is400_AndNothingIsWritten()
    {
        var host = await SiloWritesHost.GetAsync();
        var id = Guid.NewGuid().ToString();

        using var response = await SendAsync(host, HttpMethod.Post, Features, Member(), Body(id, TooLong));

        await ShouldBeInvalidIdAsync(response, "assetTypeId");
        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id)).Should().BeNull();
    }

    private static string Member()
    {
        var caller = "silo-id-" + Guid.NewGuid().ToString("N");
        SiloAuthorizationService.Callers[caller] = new SiloCaller(SiloWritesHost.SiloOrganizationId, ["features:edit", "features:delete"]);
        return caller;
    }

    private static StringContent Body(string id, string? assetTypeId = null)
    {
        var feature = new GeoFeature
        {
            Id = id,
            Geometry = new GeoPoint(-38.4934, -12.9496),
            Properties = new GeoFeatureProperties { Name = "silo feature", OrganizationId = SiloWritesHost.SiloOrganizationId },
        };
        if (assetTypeId is not null) feature.Properties.AssetTypeId = assetTypeId;

        return new StringContent(GeoJsonSerializer.SerializeFeature(feature), Encoding.UTF8, "application/json");
    }

    private static async Task<HttpResponseMessage> SendAsync(
        MembershipOrganizationHostContext host, HttpMethod method, string url, string caller, HttpContent content)
    {
        using var request = new HttpRequestMessage(method, new Uri(url, UriKind.Relative)) { Content = content };
        request.Headers.Add(MembershipAuthenticationHandler.CallerHeader, caller);
        return await host.Client.SendAsync(request);
    }

    private static async Task ShouldBeInvalidIdAsync(HttpResponseMessage response, string field)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("code").GetString().Should().Be(FeatureIdentifierTranslationExtensions.ProblemCode);
        document.RootElement.GetProperty("field").GetString().Should().Be(field);
        document.RootElement.GetProperty("maxLength").GetInt32().Should().Be(GeoFeatureIdentifiers.MaxLength);
    }
}
