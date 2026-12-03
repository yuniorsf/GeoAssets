using System.Net;
using System.Text;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using GeoAssets.Server.Tests.FeatureImport;
using GeoAssets.Server.Tests.MembershipOrganization;
using Xunit;

namespace GeoAssets.Server.Tests.SiloWrites;

/// <summary>
/// XD01-493 non-regression: without <see cref="SiloTenancy.Key"/> (the kernel, <see cref="MembershipOrganizationHost"/>,
/// whose authorization permits everything) the single-feature writes are the kernel's as before — a caller with
/// <c>features:edit</c> and no organization writes a shared (<see cref="Guid.Empty"/>) row and still edits and deletes it,
/// and there is no <c>write-access</c> route.
/// </summary>
[Collection(MembershipOrganizationHost.CollectionName)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class NoSiloTenancyFeatureWritesTests
{
    private const string Features = "/api/geoassets/features";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Kernel_SharedRow_IsStillCreatedUpdatedAndDeleted(bool membershipScope)
    {
        var host = membershipScope ? await MembershipOrganizationHost.GetEnabledAsync() : await MembershipOrganizationHost.GetDisabledAsync();
        var caller = Caller();
        var id = Guid.NewGuid().ToString();

        using (var created = await SendAsync(host, HttpMethod.Post, Features, caller, Body(id, "shared")))
        {
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        }

        var row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id);
        row.Should().NotBeNull();
        row!.OrganizationId.Should().Be(Guid.Empty);

        using (var updated = await SendAsync(host, HttpMethod.Put, $"{Features}/{id}", caller, Body(id, "shared, edited")))
        {
            updated.StatusCode.Should().Be(HttpStatusCode.NoContent, await updated.Content.ReadAsStringAsync());
        }

        row = await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id);
        row!.Name.Should().Be("shared, edited");
        row.OrganizationId.Should().Be(Guid.Empty);

        using (var deleted = await SendAsync(host, HttpMethod.Delete, $"{Features}/{id}", caller))
        {
            deleted.StatusCode.Should().Be(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync());
        }

        (await FeatureImportDatabase.FindEntityAsync(host.ConnectionString, id)).Should().BeNull();
    }

    [Fact]
    public async Task Kernel_HasNoWriteAccessRoute()
    {
        var host = await MembershipOrganizationHost.GetEnabledAsync();

        using var response = await SendAsync(host, HttpMethod.Get, $"{Features}/write-access", Caller());

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, "without a silo tenancy the id 'write-access' is just an unknown feature");
    }

    private static string Caller()
    {
        var caller = "kernel-writer-" + Guid.NewGuid().ToString("N");
        MembershipAuthorizationService.Users[caller] = (null, true);
        return caller;
    }

    private static StringContent Body(string id, string name)
    {
        var feature = new GeoFeature
        {
            Id = id,
            Geometry = new GeoPoint(-38.4932, -12.9494),
            Properties = new GeoFeatureProperties { Name = name },
        };

        return new StringContent(GeoJsonSerializer.SerializeFeature(feature), Encoding.UTF8, "application/json");
    }

    private static async Task<HttpResponseMessage> SendAsync(
        MembershipOrganizationHostContext host, HttpMethod method, string url, string caller, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(url, UriKind.Relative)) { Content = content };
        request.Headers.Add(MembershipAuthenticationHandler.CallerHeader, caller);
        return await host.Client.SendAsync(request);
    }
}
