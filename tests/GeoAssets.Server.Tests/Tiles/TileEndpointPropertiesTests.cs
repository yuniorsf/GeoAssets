using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Server.Tiles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Server.Tests.Tiles;

/// <summary>
/// XD01-512 — <c>?props=</c> on <c>/tiles/{set}/{v}/{z}/{x}/{y}.mvt</c>: the canonical list reaches the vector source and is
/// part of the tile's cache entry (another order, duplicates, repeated parameters and reserved names are the same entry;
/// different lists never share one; none is the entry of before); an invalid key is 400 <c>tiles.invalid-props</c>, too many
/// 400 <c>tiles.too-many-props</c> (<c>MaxRequestedProperties</c>, at least 8); the check runs after the URL's segments and
/// address and before the set is resolved; authentication and authorization come first; the <c>.png</c> and keyed-source
/// routes ignore the parameter.
/// </summary>
public sealed class TileEndpointPropertiesTests
{
    private static readonly Guid OrgA = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000512");
    private static readonly AssetType Poles = new() { Id = Guid.Parse("00000000-0000-0000-0000-0000000005a1"), Name = "Poles", Color = "#123456", AllowedGeometryType = GeometryType.Point };
    private static readonly TileAddress Tile = new(12, 1503, 2230);
    private static readonly TileSourceDescription BasemapV1 = new("b45e0512", ["roads"], 0, 14);

    private static Task<TileTestHost> HostAsync(params (string Key, string Value)[] settings) =>
        TileTestHost.StartAsync(
            [Poles],
            services => services.AddKeyedSingleton<IVectorTileSource>("basemap", (_, _) => new DescribedTestSource("basemap", BasemapV1)),
            settings);

    private static async Task<string> VersionAsync(HttpClient client)
    {
        var style = JsonNode.Parse(await client.GetStringAsync(new Uri("/tiles/style.json", UriKind.Relative)))!;
        return style["metadata"]!["geoassets:version"]!.GetValue<string>();
    }

    private static Uri MvtUri(string version, string query, TileAddress? tile = null, string set = "assets") =>
        new($"/tiles/{set}/{version}/{tile ?? Tile}.mvt{query}", UriKind.Relative);

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, Uri uri)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        return await client.SendAsync(request);
    }

    private static async Task<(string? Code, string? Title)> ProblemAsync(HttpResponseMessage response)
    {
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        return (problem["code"]?.GetValue<string>(), problem["title"]?.GetValue<string>());
    }

    private static IReadOnlyList<string> LastProperties(TileTestHost host) =>
        host.Vector.Requests.Should().ContainSingle().Subject.Properties;

    // ── Accepted ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task AVectorTileWithProps_Is200_AndTheSourceIsAskedForTheCanonicalList()
    {
        await using var host = await HostAsync();
        using var client = host.ClientFor(OrgA);
        var version = await VersionAsync(client);

        using var response = await GetAsync(client, MvtUri(version, "?props=TIPO,NU_ALTURA,id,TIPO"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        LastProperties(host).Should().Equal("NU_ALTURA", "TIPO");
    }

    [Fact]
    public async Task AVectorTileWithoutProps_AsksTheSourceForNone()
    {
        await using var host = await HostAsync();
        using var client = host.ClientFor(OrgA);
        var version = await VersionAsync(client);

        using var response = await GetAsync(client, MvtUri(version, string.Empty));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        LastProperties(host).Should().BeEmpty();
    }

    [Fact]
    public async Task RepeatedPropsParameters_AreJoined()
    {
        await using var host = await HostAsync();
        using var client = host.ClientFor(OrgA);
        var version = await VersionAsync(client);

        using var response = await GetAsync(client, MvtUri(version, "?props=TIPO&props=NU_ALTURA,MATERIAL"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        LastProperties(host).Should().Equal("MATERIAL", "NU_ALTURA", "TIPO");
    }

    // ── Cache entries ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("?props=NU_ALTURA,TIPO", "?props=TIPO,NU_ALTURA")]
    [InlineData("?props=NU_ALTURA,TIPO", "?props=TIPO,NU_ALTURA,TIPO,NU_ALTURA")]
    [InlineData("?props=NU_ALTURA,TIPO", "?props=TIPO&props=NU_ALTURA")]
    [InlineData("?props=NU_ALTURA,TIPO", "?props=name,NU_ALTURA,id,TIPO")]
    [InlineData("", "?props=")]
    [InlineData("", "?props=id,name,assetTypeId,layerId")]
    public async Task TheSameListInAnyForm_IsOneCacheEntry(string first, string second)
    {
        await using var host = await HostAsync();
        using var client = host.ClientFor(OrgA);
        var version = await VersionAsync(client);

        using var one = await GetAsync(client, MvtUri(version, first));
        using var two = await GetAsync(client, MvtUri(version, second));

        one.StatusCode.Should().Be(HttpStatusCode.OK);
        two.StatusCode.Should().Be(HttpStatusCode.OK);
        two.Headers.ETag!.Tag.Should().Be(one.Headers.ETag!.Tag);
        host.Vector.Calls.Should().Be(1, "the second request is a hit on the first one's entry");
        host.Cache.Count.Should().Be(1);
    }

    [Fact]
    public async Task DifferentLists_NeverShareACacheEntry_AndNoneIsTheEntryOfBefore()
    {
        await using var host = await HostAsync();
        using var client = host.ClientFor(OrgA);
        var version = await VersionAsync(client);

        foreach (var query in new[] { string.Empty, "?props=a", "?props=A", "?props=a,b", "?props=ab", "?props=b" })
        {
            using var response = await GetAsync(client, MvtUri(version, query));
            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        host.Vector.Calls.Should().Be(6);
        host.Cache.Count.Should().Be(6);
        host.Vector.Requests.Select(r => string.Join(',', r.Properties)).Should().BeEquivalentTo(["", "a", "A", "a,b", "ab", "b"]);
    }

    [Fact]
    public async Task ATileWithPropsAboveMaxCachedZoom_IsDrawnPerRequest_WithItsProps()
    {
        await using var host = await HostAsync(("GeoAssets:Tiles:MaxCachedZoom", "10"));
        using var client = host.ClientFor(OrgA);
        var version = await VersionAsync(client);

        using (await GetAsync(client, MvtUri(version, "?props=b,a"))) { }
        using (await GetAsync(client, MvtUri(version, "?props=a,b"))) { }

        host.Vector.Calls.Should().Be(2);
        host.Vector.Requests.Should().OnlyContain(r => r.Properties.SequenceEqual(new[] { "a", "b" }));
        host.Cache.Count.Should().Be(0);
    }

    // ── Refused ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("?props=a%20b")]
    [InlineData("?props=a,,b")]
    [InlineData("?props=a,")]
    [InlineData("?props=,")]
    [InlineData("?props=a%2Fb")]
    [InlineData("?props=a;b")]
    [InlineData("?props=a&props=b%20c")]
    [InlineData("?props=%C3%A7")]
    public async Task AnInvalidKey_Is400_TilesInvalidProps_AndNothingIsDrawn(string query)
    {
        await using var host = await HostAsync();
        using var client = host.ClientFor(OrgA);

        using var response = await GetAsync(client, MvtUri("v", query));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await ProblemAsync(response)).Code.Should().Be(TilePropertiesRequest.InvalidProblemCode).And.Be("tiles.invalid-props");
        host.Vector.Calls.Should().Be(0);
        host.Cache.Count.Should().Be(0);
    }

    [Fact]
    public async Task AKeyOf64Characters_IsAccepted_AndOf65_Refused()
    {
        await using var host = await HostAsync();
        using var client = host.ClientFor(OrgA);
        var version = await VersionAsync(client);

        using var ok = await GetAsync(client, MvtUri(version, "?props=" + new string('k', 64)));
        using var tooLong = await GetAsync(client, MvtUri(version, "?props=" + new string('k', 65)));

        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        tooLong.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ProblemAsync(tooLong)).Code.Should().Be("tiles.invalid-props");
    }

    [Fact]
    public async Task NineKeys_Are400_TilesTooManyProps_AndEightAreAccepted()
    {
        await using var host = await HostAsync();
        using var client = host.ClientFor(OrgA);
        var version = await VersionAsync(client);
        var eight = string.Join(',', Enumerable.Range(1, 8).Select(i => $"k{i}"));

        using var accepted = await GetAsync(client, MvtUri(version, $"?props={eight},id,name,k1"));
        using var refused = await GetAsync(client, MvtUri(version, $"?props={eight},k9"));

        accepted.StatusCode.Should().Be(HttpStatusCode.OK, "duplicates and reserved names don't count");
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ProblemAsync(refused)).Code.Should().Be(TilePropertiesRequest.TooManyProblemCode).And.Be("tiles.too-many-props");
        host.Vector.Calls.Should().Be(1);
    }

    [Fact]
    public async Task AnInvalidKey_WinsOverTooMany()
    {
        await using var host = await HostAsync();
        using var client = host.ClientFor(OrgA);
        var many = string.Join(',', Enumerable.Range(1, 12).Select(i => $"k{i}"));

        using var response = await GetAsync(client, MvtUri("v", $"?props={many},bad%20key"));

        (await ProblemAsync(response)).Code.Should().Be("tiles.invalid-props");
    }

    [Fact]
    public async Task AHigherMaxRequestedProperties_AcceptsMoreKeys()
    {
        await using var host = await HostAsync(("GeoAssets:Tiles:MaxRequestedProperties", "10"));
        using var client = host.ClientFor(OrgA);
        var version = await VersionAsync(client);
        var ten = string.Join(',', Enumerable.Range(10, 10).Select(i => $"k{i}"));

        using var response = await GetAsync(client, MvtUri(version, $"?props={ten}"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        LastProperties(host).Should().HaveCount(10);
    }

    // ── Order of the checks ───────────────────────────────────────────────────

    [Fact]
    public async Task BadPropsOnAnUnknownSet_Is400_NotTheSets404()
    {
        await using var host = await HostAsync();
        using var client = host.ClientFor(OrgA);

        using var badProps = await GetAsync(client, MvtUri("v", "?props=a%20b", set: "roads"));
        using var goodProps = await GetAsync(client, MvtUri("v", "?props=a", set: "roads"));

        badProps.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ProblemAsync(badProps)).Code.Should().Be("tiles.invalid-props");
        goodProps.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("/tiles/as%24ets/v/12/0/0.mvt?props=a%20b", "Invalid tile URL")]
    [InlineData("/tiles/assets/v%20x/12/0/0.mvt?props=a%20b", "Invalid tile URL")]
    [InlineData("/tiles/assets/v/25/0/0.mvt?props=a%20b", "Invalid tile address")]
    [InlineData("/tiles/assets/v/12/4096/0.mvt?props=a%20b", "Invalid tile address")]
    public async Task ABadSegmentOrAddress_IsReportedBeforeTheProps(string path, string title)
    {
        await using var host = await HostAsync();

        using var response = await GetAsync(host.ClientFor(OrgA), new Uri(path, UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await ProblemAsync(response);
        problem.Title.Should().Be(title);
        problem.Code.Should().BeNull();
    }

    [Theory]
    [InlineData("?props=a%20b")]
    [InlineData("?props=k1,k2,k3,k4,k5,k6,k7,k8,k9")]
    public async Task AnAnonymousCaller_Is401_AndACallerWithoutFeaturesRead_403_WhateverTheProps(string query)
    {
        await using var host = await HostAsync();

        using var anonymous = await GetAsync(host.ClientFor(organization: null), MvtUri("v", query));
        using var denied = await GetAsync(host.ClientFor(OrgA, withFeaturesRead: false), MvtUri("v", query));

        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await anonymous.Content.ReadAsStringAsync()).Should().NotContain("tiles.");
        (await denied.Content.ReadAsStringAsync()).Should().NotContain("tiles.");
        host.Vector.Calls.Should().Be(0);
    }

    // ── Routes that ignore props ──────────────────────────────────────────────

    [Theory]
    [InlineData("?props=a%20b")]
    [InlineData("?props=k1,k2,k3,k4,k5,k6,k7,k8,k9")]
    [InlineData("?props=NU_ALTURA")]
    public async Task APngTile_IgnoresProps_AndSharesTheEntryOfNone(string query)
    {
        await using var host = await HostAsync(("GeoAssets:Tiles:Lod:RasterFromZoom", "0"), ("GeoAssets:Tiles:Lod:VectorFromZoom", "20"));
        using var client = host.ClientFor(OrgA);
        var version = await VersionAsync(client);

        using var plain = await GetAsync(client, new Uri($"/tiles/assets/{version}/{Tile}.png", UriKind.Relative));
        var cached = host.Cache.Count;
        using var withProps = await GetAsync(client, new Uri($"/tiles/assets/{version}/{Tile}.png{query}", UriKind.Relative));

        plain.StatusCode.Should().Be(HttpStatusCode.OK);
        withProps.StatusCode.Should().Be(HttpStatusCode.OK);
        withProps.Headers.ETag!.Tag.Should().Be(plain.Headers.ETag!.Tag);
        host.Raster.Metatiles.Should().Be(1, "the second request is a hit on the first one's entry");
        host.Cache.Count.Should().Be(cached);
    }

    [Theory]
    [InlineData("?props=a%20b")]
    [InlineData("?props=k1,k2,k3,k4,k5,k6,k7,k8,k9")]
    [InlineData("?props=NU_ALTURA")]
    public async Task AKeyedSourceTile_IgnoresProps(string query)
    {
        await using var host = await HostAsync();
        using var client = host.ClientFor(OrgA);
        var source = (DescribedTestSource)host.Services.GetRequiredKeyedService<IVectorTileSource>("basemap");

        using var plain = await GetAsync(client, new Uri($"/tiles/sources/basemap/{BasemapV1.Version}/{Tile}.mvt", UriKind.Relative));
        using var withProps = await GetAsync(client, new Uri($"/tiles/sources/basemap/{BasemapV1.Version}/{Tile}.mvt{query}", UriKind.Relative));

        plain.StatusCode.Should().Be(HttpStatusCode.OK);
        withProps.StatusCode.Should().Be(HttpStatusCode.OK);
        withProps.Headers.ETag!.Tag.Should().Be(plain.Headers.ETag!.Tag);
        source.Calls.Should().Be(1, "the second request is a hit on the first one's entry");
        source.Requests.Should().OnlyContain(r => r.Properties.Count == 0);
    }
}
