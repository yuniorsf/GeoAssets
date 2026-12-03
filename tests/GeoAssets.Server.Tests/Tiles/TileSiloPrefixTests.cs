using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Server.Tiles;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Server.Tests.Tiles;

/// <summary>
/// XD01-483 — a silo behind the gateway's <c>/silos/{tenantDomain}/tiles/**</c> route: <c>style.json</c> writes every
/// tile URL (layer-set vector and raster tiers, keyed sources) under the <c>X-Forwarded-Prefix</c> the gateway sends, from
/// a trusted peer only (<see cref="ForwardedPrefixTrust"/>); without a prefix, or from an untrusted peer, the style is
/// byte for byte what it was; and every answer of the tile routes varies by <c>X-Tenant-Domain</c>.
/// </summary>
[Trait("Category", "Contract")]
[Trait("SubCategory", "Gateway")]
public sealed class TileSiloPrefixTests
{
    private const string GatewayPeer = "10.1.2.3";
    private const string Prefix = "/silos/coelba.local";
    private const string PublicOrigin = "http://localhost:8090";

    private static readonly Guid OrgA = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000483");
    private static readonly AssetType Poles = new() { Id = Guid.Parse("00000000-0000-0000-0000-0000000004c1"), Name = "Poles", Color = "#123456", AllowedGeometryType = GeometryType.Point };
    private static readonly TileSourceDescription BasemapV1 = new("b45e0001", ["roads"], 0, 14);
    private static readonly TileSourceDescription OrthoV1 = new("0e7a0001", ["ortho"], 0, 19);

    private static readonly (string Key, string Value)[] BothTiers = [("GeoAssets:Tiles:Lod:RasterFromZoom", "0"), ("GeoAssets:Tiles:Lod:VectorFromZoom", "14")];

    private static readonly (string Key, string Value)[] TrustTheGatewaysNetwork = [("GeoAssets:ForwardedPrefix:TrustedNetworks:0", "10.0.0.0/8")];

    private static Task<TileTestHost> HostAsync(bool keyedSources, params (string Key, string Value)[] settings) =>
        TileTestHost.StartAsync(
            [Poles],
            services =>
            {
                if (!keyedSources) return;
                services.AddKeyedSingleton<IVectorTileSource>("basemap", (_, _) => new DescribedTestSource("basemap", BasemapV1));
                services.AddKeyedSingleton<IRasterTileSource>("ortho", (_, _) => new DescribedTestSource("ortho", OrthoV1));
            },
            [.. BothTiers, .. settings]);

    /// <summary>The style as the gateway asks for it: its forwarded proto and host, <paramref name="prefix"/> when given, from <paramref name="peer"/> when given.</summary>
    private static async Task<HttpResponseMessage> StyleAsync(HttpClient client, string? prefix, string? peer, string? ifNoneMatch = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/tiles/style.json", UriKind.Relative));
        request.Headers.Add("X-Forwarded-Proto", "http");
        request.Headers.Add("X-Forwarded-Host", "localhost:8090");
        request.Headers.Add("X-Forwarded-For", "203.0.113.9");
        if (prefix is not null) request.Headers.Add("X-Forwarded-Prefix", prefix);
        if (peer is not null) request.Headers.Add(TileTestHost.PeerHeader, peer);
        if (ifNoneMatch is not null) request.Headers.IfNoneMatch.ParseAdd(ifNoneMatch);
        return await client.SendAsync(request);
    }

    private static async Task<byte[]> StyleBodyAsync(TileTestHost host, string? prefix, string? peer)
    {
        using var response = await StyleAsync(host.ClientFor(OrgA), prefix, peer);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsByteArrayAsync();
    }

    private static List<string> TileUrls(byte[] style) =>
        [.. JsonNode.Parse(style)!["sources"]!.AsObject().SelectMany(source => source.Value!["tiles"]!.AsArray().Select(url => url!.GetValue<string>()))];

    private static string VersionOf(byte[] style) => JsonNode.Parse(style)!["metadata"]!["geoassets:version"]!.GetValue<string>();

    private static System.Net.Http.Headers.HttpHeaderValueCollection<string> Vary(HttpResponseMessage response) => response.Headers.Vary;

    // ── Prefixed tile URLs ────────────────────────────────────────────────────

    [Fact]
    public async Task BehindTheSiloPrefix_FromTheGateway_EveryTileUrlIsUnderThePrefix_LayerSetTiersAndKeyedSources()
    {
        await using var host = await HostAsync(keyedSources: true, TrustTheGatewaysNetwork);

        var style = await StyleBodyAsync(host, Prefix, GatewayPeer);

        var version = VersionOf(style);
        TileUrls(style).Should().BeEquivalentTo(
            $"{PublicOrigin}{Prefix}/tiles/assets/{version}/{{z}}/{{x}}/{{y}}.mvt",
            $"{PublicOrigin}{Prefix}/tiles/assets/{version}/{{z}}/{{x}}/{{y}}.png",
            $"{PublicOrigin}{Prefix}/tiles/sources/basemap/{BasemapV1.Version}/{{z}}/{{x}}/{{y}}.mvt",
            $"{PublicOrigin}{Prefix}/tiles/sources/ortho/{OrthoV1.Version}/{{z}}/{{x}}/{{y}}.png");
        System.Text.Encoding.UTF8.GetString(style).Replace($"{PublicOrigin}{Prefix}/tiles/", string.Empty, StringComparison.Ordinal)
            .Should().NotContain("/tiles/", "no URL of the style escapes the prefix");
    }

    [Theory]
    [InlineData("/silos/coelba.local/", "/silos/coelba.local")]
    [InlineData("/a b", "/a%20b")]
    public async Task ThePrefix_LosesItsTrailingSlash_AndIsEscapedAsAPath(string prefix, string expected)
    {
        await using var host = await HostAsync(keyedSources: false, TrustTheGatewaysNetwork);

        var style = await StyleBodyAsync(host, prefix, GatewayPeer);

        TileUrls(style).Should().OnlyContain(url => url.StartsWith($"{PublicOrigin}{expected}/tiles/assets/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutAPrefix_TheStyleIsByteForByteTheUnprefixedStyle_TrustConfiguredOrNot()
    {
        await using var trusting = await HostAsync(keyedSources: true, TrustTheGatewaysNetwork);
        await using var plain = await HostAsync(keyedSources: true);

        var fromTrusting = await StyleBodyAsync(trusting, prefix: null, GatewayPeer);
        var fromPlain = await StyleBodyAsync(plain, prefix: null, GatewayPeer);

        fromTrusting.Should().Equal(fromPlain);
        TileUrls(fromTrusting).Should().OnlyContain(url => url.StartsWith($"{PublicOrigin}/tiles/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutAPrefix_TheBodyIsTheStyleDocumentAtTheForwardedOrigin_AsBefore()
    {
        await using var host = await HostAsync(keyedSources: false, TrustTheGatewaysNetwork);

        var body = await StyleBodyAsync(host, prefix: null, GatewayPeer);

        var descriptor = TileLayerSetDescriptor.Resolve(TileLayerSetDescriptor.AllAssetTypes, host.Catalog, host.Serving.Lod)!;
        var expected = JsonSerializer.SerializeToUtf8Bytes(
            TileStyleDocument.Build(descriptor, VersionOf(body), PublicOrigin, host.Serving.Options.MaxCachedZoom, []));
        body.Should().Equal(expected);
    }

    // ── Untrusted prefixes ────────────────────────────────────────────────────

    [Theory]
    [InlineData(false, GatewayPeer)]
    [InlineData(true, "192.0.2.7")]
    [InlineData(true, "::1")]
    [InlineData(true, null)]
    public async Task APrefixFromAnUntrustedPeer_IsIgnored_AndTheStyleIsTheUnprefixedOne(bool trustConfigured, string? peer)
    {
        await using var host = trustConfigured ? await HostAsync(keyedSources: true, TrustTheGatewaysNetwork) : await HostAsync(keyedSources: true);

        var spoofed = await StyleBodyAsync(host, "/silos/evil.local", peer);
        var unprefixed = await StyleBodyAsync(host, prefix: null, peer);

        spoofed.Should().Equal(unprefixed);
        TileUrls(spoofed).Should().OnlyContain(url => url.StartsWith($"{PublicOrigin}/tiles/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("192.0.2.10", true)]
    [InlineData("::ffff:192.0.2.10", true)]
    [InlineData("192.0.2.11", false)]
    [InlineData("::ffff:10.9.8.7", true)]
    [InlineData("11.0.0.1", false)]
    public async Task ATrustedProxyOrAnAddressInATrustedNetwork_IPv4MappedIncluded_MayNameThePrefix(string peer, bool trusted)
    {
        await using var host = await HostAsync(
            keyedSources: false, ("GeoAssets:ForwardedPrefix:TrustedProxies:0", "192.0.2.10"), ("GeoAssets:ForwardedPrefix:TrustedNetworks:0", "10.0.0.0/8"));

        var style = await StyleBodyAsync(host, Prefix, peer);

        TileUrls(style).Should().OnlyContain(url => url.StartsWith(trusted ? $"{PublicOrigin}{Prefix}/tiles/" : $"{PublicOrigin}/tiles/", StringComparison.Ordinal));
    }

    // ── Vary ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheStyle_AndItsRevalidation_VaryByTheTenantDomain()
    {
        await using var host = await HostAsync(keyedSources: false, TrustTheGatewaysNetwork);
        using var client = host.ClientFor(OrgA);

        using var style = await StyleAsync(client, Prefix, GatewayPeer);
        using var again = await StyleAsync(client, Prefix, GatewayPeer, style.Headers.ETag!.Tag);

        Vary(style).Should().Contain("X-Tenant-Domain");
        again.StatusCode.Should().Be(HttpStatusCode.NotModified);
        Vary(again).Should().Contain("X-Tenant-Domain");
    }

    [Fact]
    public async Task EveryTile_VariesByTheTenantDomain_AnEncodedOneByTheContentCodingToo_AndItsCacheControlIsUnchanged()
    {
        await using var host = await HostAsync(keyedSources: true);
        using var client = host.ClientFor(OrgA);
        var version = VersionOf(await StyleBodyAsync(host, prefix: null, peer: null));

        var vector = await GetAsync(client, $"/tiles/assets/{version}/14/6060/8650.mvt");
        var raster = await GetAsync(client, $"/tiles/assets/{version}/12/1503/2230.png");
        var keyedVector = await GetAsync(client, $"/tiles/sources/basemap/{BasemapV1.Version}/12/1503/2230.mvt");
        var keyedRaster = await GetAsync(client, $"/tiles/sources/ortho/{OrthoV1.Version}/12/1503/2230.png");
        var stale = await GetAsync(client, "/tiles/assets/0000/12/1503/2230.png");

        foreach (var response in new[] { vector, raster, keyedVector, keyedRaster, stale })
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK, response.RequestMessage!.RequestUri!.ToString());
            Vary(response).Should().Contain("X-Tenant-Domain", response.RequestMessage!.RequestUri!.ToString());
        }

        Vary(vector).Should().Contain("Accept-Encoding");
        Vary(keyedVector).Should().Contain("Accept-Encoding");
        CacheControl(vector).Should().Be(TileEndpointExtensions.ImmutableCacheControl);
        CacheControl(raster).Should().Be(TileEndpointExtensions.ImmutableCacheControl);
        CacheControl(keyedRaster).Should().Be(TileEndpointExtensions.ImmutableCacheControl);
        CacheControl(stale).Should().Be(TileEndpointExtensions.RevalidateCacheControl);
        foreach (var response in new[] { vector, raster, keyedVector, keyedRaster, stale }) response.Dispose();
    }

    [Theory]
    [InlineData("/tiles/assets/v/25/0/0.mvt", HttpStatusCode.BadRequest)]
    [InlineData("/tiles/roads/v/12/0/0.mvt", HttpStatusCode.NotFound)]
    [InlineData("/tiles/sources/nope/v/12/0/0.png", HttpStatusCode.NotFound)]
    [InlineData("/tiles/style.json?layers=roads", HttpStatusCode.NotFound)]
    public async Task ABadOrUnknownTile_VariesByTheTenantDomainToo(string path, HttpStatusCode expected)
    {
        await using var host = await HostAsync(keyedSources: false);

        using var response = await GetAsync(host.ClientFor(OrgA), path);

        response.StatusCode.Should().Be(expected);
        Vary(response).Should().Contain("X-Tenant-Domain");
    }

    // ── Configuration ─────────────────────────────────────────────────────────

    [Fact]
    public void NothingConfigured_OrOnlyBlankEntries_TrustsNoOne()
    {
        ForwardedPrefixTrust.From(Configuration()).Should().BeSameAs(ForwardedPrefixTrust.None);
        var blank = ForwardedPrefixTrust.From(Configuration(("GeoAssets:ForwardedPrefix:TrustedNetworks:0", " "), ("GeoAssets:ForwardedPrefix:TrustedProxies", "")));

        blank.IsEmpty.Should().BeTrue();
        blank.Trusts(IPAddress.Loopback).Should().BeFalse("not even loopback is trusted by default");
        ForwardedPrefixTrust.None.Trusts(null).Should().BeFalse();
    }

    [Fact]
    public void ASingleValue_IsAOneEntryList()
    {
        var trust = ForwardedPrefixTrust.From(Configuration(("GeoAssets:ForwardedPrefix:TrustedNetworks", "172.16.0.0/12")));

        trust.Trusts(IPAddress.Parse("172.22.0.5")).Should().BeTrue();
        trust.Trusts(IPAddress.Parse("172.32.0.5")).Should().BeFalse();
        trust.Trusts(null).Should().BeFalse("an unknown peer is never trusted");
    }

    [Theory]
    [InlineData("GeoAssets:ForwardedPrefix:TrustedProxys:0", "10.0.0.1", "*'GeoAssets:ForwardedPrefix:TrustedProxys' is not a setting*")]
    [InlineData("GeoAssets:ForwardedPrefix:TrustedProxies:0", "gateway", "*'GeoAssets:ForwardedPrefix:TrustedProxies:0' must be an IP address*")]
    [InlineData("GeoAssets:ForwardedPrefix:TrustedNetworks:0", "10.0.0.0", "*'GeoAssets:ForwardedPrefix:TrustedNetworks:0' must be a CIDR network*")]
    [InlineData("GeoAssets:ForwardedPrefix:TrustedNetworks:0:x", "10.0.0.0/8", "*'GeoAssets:ForwardedPrefix:TrustedNetworks:0' must be a value*")]
    public void AnUnknownKeyOrAnInvalidValue_FailsTheStartup(string key, string value, string message)
    {
        var services = new ServiceCollection();

        var act = () => services.AddTileServing(Configuration((key, value)));

        act.Should().Throw<InvalidOperationException>().WithMessage(message);
    }

    [Fact]
    public void AddTileServing_RegistersTheConfiguredTrust()
    {
        var services = new ServiceCollection();
        services.AddTileServing(Configuration(("GeoAssets:ForwardedPrefix:TrustedProxies:0", "192.0.2.10")));

        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<ForwardedPrefixTrust>().Trusts(IPAddress.Parse("192.0.2.10")).Should().BeTrue();
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))).Build();

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        return await client.SendAsync(request);
    }

    private static string CacheControl(HttpResponseMessage response) => response.Headers.NonValidated["Cache-Control"].ToString();
}
