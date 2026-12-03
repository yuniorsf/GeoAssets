using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Server.Tests.FeatureImport;
using Xunit;

namespace GeoAssets.Server.Tests.MembershipOrganization;

/// <summary>
/// XD01-492: a caller whose token names an organization other than the one its identity record names is refused —
/// <c>403</c>, problem code <c>organization.mismatch</c> — before anything reads, whether
/// <c>GeoAssets:Tenancy:OrganizationFromMembership</c> is on or off; a token naming the record's organization, or one
/// the record does not contradict, proceeds and reads that organization's features.
/// </summary>
[Collection(MembershipOrganizationHost.CollectionName)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class OrganizationMismatchEndpointTests
{
    private const double Lon = -38.476;
    private const double Lat = -12.932;

    public static TheoryData<bool> Settings => new() { true, false };

    [Theory]
    [MemberData(nameof(Settings))]
    public async Task TokenNamesAnotherOrganization_Is403OrganizationMismatch(bool membershipScope)
    {
        var host = await HostAsync(membershipScope);
        var (organization, featureId) = await SeedOrganizationFeatureAsync(host);
        var caller = Caller(organization);

        using var response = await GetAsync(host, $"/api/geoassets/features/{featureId}", caller, tokenOrganization: Guid.NewGuid());

        await ShouldBeMismatchAsync(response);
    }

    [Theory]
    [MemberData(nameof(Settings))]
    public async Task TokenNamesAnotherOrganization_IsRefusedOnWmsToo(bool membershipScope)
    {
        var host = await HostAsync(membershipScope);
        var caller = Caller(Guid.NewGuid());

        using var response = await GetAsync(host, FeatureInfoUrl(), caller, tokenOrganization: Guid.NewGuid());

        await ShouldBeMismatchAsync(response);
    }

    [Theory]
    [MemberData(nameof(Settings))]
    public async Task TokenNamesAnotherOrganizationThanAnInactiveRecord_IsStillRefused(bool membershipScope)
    {
        var host = await HostAsync(membershipScope);
        var caller = Caller(Guid.NewGuid(), isActive: false);

        using var response = await GetAsync(host, FeatureInfoUrl(), caller, tokenOrganization: Guid.NewGuid());

        await ShouldBeMismatchAsync(response);
    }

    [Theory]
    [MemberData(nameof(Settings))]
    public async Task TokenNamesTheRecordsOrganization_Proceeds_AndReadsItsFeatures(bool membershipScope)
    {
        var host = await HostAsync(membershipScope);
        var (organization, featureId) = await SeedOrganizationFeatureAsync(host);
        var caller = Caller(organization);

        using var byId = await GetAsync(host, $"/api/geoassets/features/{featureId}", caller, tokenOrganization: organization);
        var featureInfo = await GetFeatureInfoIdsAsync(host, caller, organization);

        byId.StatusCode.Should().Be(HttpStatusCode.OK, await byId.Content.ReadAsStringAsync());
        featureInfo.Should().Contain(featureId);
    }

    [Theory]
    [MemberData(nameof(Settings))]
    public async Task TokenOrganizationWithoutARecordOrganization_Proceeds_AndReadsItsFeatures(bool membershipScope)
    {
        var host = await HostAsync(membershipScope);
        var (organization, featureId) = await SeedOrganizationFeatureAsync(host);
        var caller = Caller(organizationId: null);

        using var byId = await GetAsync(host, $"/api/geoassets/features/{featureId}", caller, tokenOrganization: organization);

        byId.StatusCode.Should().Be(HttpStatusCode.OK, await byId.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SettingOff_MemberWithoutATokenOrganization_IsNotRefused_AndSeesOnlySharedFeatures()
    {
        var host = await MembershipOrganizationHost.GetDisabledAsync();
        var (organization, featureId) = await SeedOrganizationFeatureAsync(host);
        var caller = Caller(organization);

        using var byId = await GetAsync(host, $"/api/geoassets/features/{featureId}", caller);

        byId.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static Task<MembershipOrganizationHostContext> HostAsync(bool membershipScope) =>
        membershipScope ? MembershipOrganizationHost.GetEnabledAsync() : MembershipOrganizationHost.GetDisabledAsync();

    private static async Task ShouldBeMismatchAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, body);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("status").GetInt32().Should().Be(403);
        document.RootElement.GetProperty("code").GetString().Should().Be("organization.mismatch");
    }

    private static string Caller(Guid? organizationId, bool isActive = true)
    {
        var caller = "mismatch-" + Guid.NewGuid().ToString("N");
        MembershipAuthorizationService.Users[caller] = (organizationId, isActive);
        return caller;
    }

    private static async Task<(Guid Organization, string FeatureId)> SeedOrganizationFeatureAsync(MembershipOrganizationHostContext host)
    {
        var organization = Guid.NewGuid();
        var type = await FeatureImportDatabase.SeedAssetTypeAsync(host.ConnectionString, organization, GeometryType.Point);
        var featureId = FeatureImportRequests.NewId();
        var importer = Caller(organizationId: null);

        using var request = new HttpRequestMessage(HttpMethod.Post,
            new Uri(FeatureImportRequests.ChunkUrl(organization, "mismatch-run", "mismatch/POSTE"), UriKind.Relative))
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(FeatureImportRequests.Ndjson(
                [FeatureImportRequests.Feature(featureId, type, new GeoPoint(Lon, Lat))]))),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-ndjson");
        request.Headers.Add(MembershipAuthenticationHandler.CallerHeader, importer);
        request.Headers.Add(MembershipAuthenticationHandler.RolesHeader, FeatureImportRequests.ServiceCaller);
        using var response = await host.Client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        return (organization, featureId);
    }

    private static async Task<HttpResponseMessage> GetAsync(
        MembershipOrganizationHostContext host, string url, string caller, Guid? tokenOrganization = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url, UriKind.Relative));
        request.Headers.Add(MembershipAuthenticationHandler.CallerHeader, caller);
        if (tokenOrganization is { } organization)
        {
            request.Headers.Add(MembershipAuthenticationHandler.OrganizationHeader, organization.ToString("D"));
        }

        return await host.Client.SendAsync(request);
    }

    private static string FeatureInfoUrl()
    {
        const double half = 0.001;
        var bbox = FormattableString.Invariant($"{Lon - half},{Lat - half},{Lon + half},{Lat + half}");
        return $"/wms?SERVICE=WMS&VERSION=1.1.1&REQUEST=GetFeatureInfo&LAYERS=geoassets:feature&QUERY_LAYERS=geoassets:feature&SRS=EPSG:4326&BBOX={bbox}&WIDTH=100&HEIGHT=100&I=50&J=50&FEATURE_COUNT=50&INFO_FORMAT=application/json";
    }

    private static async Task<IReadOnlyList<string>> GetFeatureInfoIdsAsync(
        MembershipOrganizationHostContext host, string caller, Guid tokenOrganization)
    {
        using var response = await GetAsync(host, FeatureInfoUrl(), caller, tokenOrganization);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("features").EnumerateArray().Select(f => f.GetProperty("id").GetString()!).ToList();
    }
}
