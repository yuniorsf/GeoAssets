using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Providers;
using GeoAssets.Core.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Provider.Rest.Tests;

/// <summary>
/// XD01-484 — the <c>rest</c> plugin's optional tenant domain: the distributor silo the gateway routes the entry's requests
/// to. Each request of that entry carries <c>X-Tenant-Domain</c> (and no other entry's does), the entry names its silo for
/// the map (<see cref="IRemoteAssetProvider.TenantDomain"/>), never loads the silo's catalog and — without write access
/// (XD01-494: the silo's <c>features/write-access</c> answer, read at connect) — drops every write; blank is the kernel, as
/// before; anything but a host name is refused at create.
/// </summary>
public sealed class RestProviderTenantDomainTests
{
    private const string Gateway = "http://localhost:8090/api/geoassets";
    private static readonly IServiceProvider Services = new ServiceCollection().BuildServiceProvider();

    private static HttpResponseMessage EmptyArray() =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<object>()) };

    private static Task<IAssetProvider> CreateAsync(RestProviderFactory factory, string? tenantDomain)
    {
        var config = new ProviderConfig(new Dictionary<string, string>(StringComparer.Ordinal) { ["url"] = Gateway });
        if (tenantDomain is not null) config.Set("tenantDomain", tenantDomain);
        return new RestProviderPlugin(factory).CreateAsync(config, Services);
    }

    private static string? TenantHeader(HttpRequestMessage request) =>
        request.Headers.TryGetValues(TenantDomain.Header, out var values) ? string.Join(",", values) : null;

    [Fact]
    public void ConfigFields_OfferAnOptionalTenantDomain()
    {
        var plugin = new RestProviderPlugin(new RestProviderFactory(new FakeHttpClientFactory(new FakeHttpMessageHandler(_ => EmptyArray()))));

        var field = plugin.ConfigFields.Should().ContainSingle(f => f.Key == "tenantDomain").Subject;
        field.Required.Should().BeFalse();
        field.Placeholder.Should().Be("coelba.local");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task NoTenantDomain_IsTheKernel_AsBefore(string? tenantDomain)
    {
        var handler = new FakeHttpMessageHandler(_ => EmptyArray());

        var provider = await CreateAsync(new RestProviderFactory(new FakeHttpClientFactory(handler)), tenantDomain);

        ((IRemoteAssetProvider)provider).TenantDomain.Should().BeNull();
        provider.GetRenderCapabilities().Should().Be(RestAssetProvider.Capabilities);
        handler.Requests.Should().OnlyContain(r => TenantHeader(r) == null);
        handler.Requests.Select(r => r.RequestUri!.AbsolutePath).Should().Contain("/api/geoassets/features");
    }

    [Theory]
    [InlineData("coelba.local", "coelba.local")]
    [InlineData("  cemar.local ", "cemar.local")]
    [InlineData("localhost", "localhost")]
    public async Task AHostName_IsTheSilo_AndEveryRequestOfTheEntryCarriesIt(string tenantDomain, string expected)
    {
        var handler = new FakeHttpMessageHandler(_ => EmptyArray());
        var factory = new FakeHttpClientFactory(handler);

        var provider = await CreateAsync(new RestProviderFactory(factory), tenantDomain);
        await provider.GetInBoundsRawJsonAsync(-38.6, -13.0, -38.4, -12.8);

        factory.RequestedNames.Should().OnlyContain(n => n == "GeoAssetsServer", "the silo's requests carry the gateway's bearer");
        ((IRemoteAssetProvider)provider).TenantDomain.Should().Be(expected);
        ((IRemoteAssetProvider)provider).BaseAddress.Should().Be(new Uri(Gateway + "/"));
        handler.Requests.Should().NotBeEmpty().And.OnlyContain(r => TenantHeader(r) == expected);
    }

    [Theory]
    [InlineData("coelba.local\r\nX-Injected: 1")]
    [InlineData("coelba local")]
    [InlineData("coelba.local/")]
    [InlineData("-coelba.local")]
    [InlineData("coelba..local")]
    [InlineData("https://coelba.local")]
    public async Task AnythingButAHostName_IsRefusedAtCreate_BeforeAnyRequest(string tenantDomain)
    {
        var handler = new FakeHttpMessageHandler(_ => EmptyArray());

        var create = () => CreateAsync(new RestProviderFactory(new FakeHttpClientFactory(handler)), tenantDomain);

        await create.Should().ThrowAsync<InvalidOperationException>().WithMessage("*not a host name*");
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public Task TheFactory_RefusesAnInvalidDomain_Too()
    {
        var factory = new RestProviderFactory(new FakeHttpClientFactory(new FakeHttpMessageHandler(_ => EmptyArray())));

        var create = () => factory.CreateAsync(Gateway, "not a domain");

        return create.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task TheHeader_GoesOnlyOnTheSilosEntry_NotOnAnotherEntryOfTheSameFactory()
    {
        var handler = new FakeHttpMessageHandler(_ => EmptyArray());
        var factory = new RestProviderFactory(new FakeHttpClientFactory(handler));

        var silo = await factory.CreateAsync(Gateway, "coelba.local");
        var siloRequests = handler.Requests.Count;
        var kernel = await factory.CreateAsync(Gateway);
        await kernel.GetInBoundsRawJsonAsync(-38.6, -13.0, -38.4, -12.8);
        await silo.GetInBoundsRawJsonAsync(-38.6, -13.0, -38.4, -12.8);

        handler.Requests.Take(siloRequests).Should().OnlyContain(r => TenantHeader(r) == "coelba.local");
        handler.Requests.Skip(siloRequests).SkipLast(1).Should().NotBeEmpty().And.OnlyContain(r => TenantHeader(r) == null);
        TenantHeader(handler.Requests[^1]).Should().Be("coelba.local");
    }

    [Fact]
    public async Task ASilosEntry_NeverLoadsTheCatalog_OnlyWhatItsFeaturesAreStyledWith()
    {
        var handler = new FakeHttpMessageHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/features", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
            : EmptyArray());

        var provider = await new RestProviderFactory(new FakeHttpClientFactory(handler)).CreateAsync(Gateway, "coelba.local");

        provider.GetAll().Should().BeEmpty();
        handler.Requests.Select(r => r.RequestUri!.AbsolutePath).Should().BeEquivalentTo(
            "/api/geoassets/asset-types", "/api/geoassets/layers", "/api/geoassets/layer-rules",
            "/api/geoassets/features/write-access");
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ASilosEntry_WithoutWriteAccess_IsReadOnly_ItDropsEveryWriteAndSendsNothing(HttpStatusCode writeAccess)
    {
        var handler = new FakeHttpMessageHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/features/write-access", StringComparison.Ordinal)
            ? new HttpResponseMessage(writeAccess)
            : EmptyArray());
        var provider = await new RestProviderFactory(new FakeHttpClientFactory(handler)).CreateAsync(Gateway, "coelba.local");
        var sent = handler.Requests.Count;
        var raised = 0;
        provider.FeatureAdded += (_, _) => raised++;
        provider.FeatureUpdated += (_, _) => raised++;
        provider.FeatureDeleted += (_, _) => raised++;
        provider.CollectionChanged += (_, _) => raised++;
        var pole = new GeoFeature { Id = "p1", Geometry = new GeoPoint(-38.5, -12.9) };
        var types = provider.GetAssetTypes().Count;

        provider.Add(pole);
        provider.Update(pole);
        provider.AddRange([pole]);
        provider.Delete("p1");
        provider.Clear();
        provider.LoadAll([pole]);
        provider.AddAssetType(new AssetType { Name = "x" });
        provider.DeleteAssetType(AssetType.Point.Id);
        provider.AddLayer(new Layer { Name = "l" });
        provider.DeleteLayer(Guid.NewGuid());
        provider.AddLayerRule(new LayerRule { AssetTypeId = AssetType.Point.Id, LayerId = Guid.NewGuid() });
        provider.DeleteLayerRule(Guid.NewGuid());

        provider.GetById("p1").Should().BeNull();
        provider.GetAssetTypes().Should().HaveCount(types);
        raised.Should().Be(0);
        handler.Requests.Should().HaveCount(sent, "nothing reaches the silo");
        ((ISiloWriteAccessSource)provider).WriteAccess.Should().Be(SiloFeatureWriteAccess.None);
        provider.GetRenderCapabilities().Should().Be(RestAssetProvider.SiloCapabilities);
        RestAssetProvider.SiloCapabilities.HasFlag(ProviderRenderCapabilities.InteractiveEditing).Should().BeFalse();
        RestAssetProvider.SiloCapabilities.HasFlag(ProviderRenderCapabilities.VectorImport).Should().BeFalse();
        RestAssetProvider.SiloCapabilities.HasFlag(ProviderRenderCapabilities.HybridLod).Should().BeTrue();
    }

    [Fact]
    public async Task ASilosViewportPage_IsTheBoundedFeaturesBoundsRead_WithTheHeader()
    {
        var handler = new FakeHttpMessageHandler(_ => EmptyArray());
        var provider = await new RestProviderFactory(new FakeHttpClientFactory(handler)).CreateAsync(Gateway, "coelba.local");

        await foreach (var _ in provider.GetInBoundsRawJsonChunksAsync(new ViewportQuery(new BoundingBox(-38.6, -13.0, -38.4, -12.8), 16)))
        {
        }

        var read = handler.Requests[^1];
        read.RequestUri!.AbsolutePath.Should().Be("/api/geoassets/features/bounds");
        read.RequestUri.Query.Should().Contain("zoom=16");
        TenantHeader(read).Should().Be("coelba.local");
    }
}
