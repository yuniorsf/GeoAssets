using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Server.Tests.MembershipOrganization;
using Xunit;

namespace GeoAssets.Server.Tests.SiloWrites;

/// <summary>
/// XD01-497 on the real kernel host configured as a silo (<see cref="SiloWritesHost"/>): a caller of another organization
/// reads the silo's features its <c>OrganizationGrant</c> reaches with <c>features:read</c> — by id, in
/// <c>GET /features/bounds</c> and in its MVT tiles — narrowed to the grant's scopes; without such a grant a silo feature
/// is a <c>404</c> and absent from both lists, a revoked grant takes it out of the next tile, two callers of one
/// organization whose reads differ never share a tile, and an owner write moves a grantee's tile <c>{v}</c>. The silo's
/// own members read as before. Each test writes its features at a random spot of its own.
/// </summary>
[Collection(SiloWritesHost.CollectionName)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class SiloFeatureReadsEndpointTests
{
    private const string Features = "/api/geoassets/features";
    private const string Read = "features:read";
    private const string Edit = "features:edit";
    private const int TileZoom = 16;

    private static readonly Guid Silo = SiloWritesHost.SiloOrganizationId;
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim AssetTypeLock = new(1, 1);
    private static string? _assetTypeId;

    private sealed record Spot(double Lon, double Lat)
    {
        public static Spot New() => new(
            -45 + (RandomNumberGenerator.GetInt32(0, 1_000_000) / 100_000.0),
            -15 + (RandomNumberGenerator.GetInt32(0, 1_000_000) / 100_000.0));

        public string BoundsQuery => string.Create(
            CultureInfo.InvariantCulture, $"minLon={Lon - 0.001}&minLat={Lat - 0.001}&maxLon={Lon + 0.001}&maxLat={Lat + 0.001}");

        public TileAddress Tile => TileAddress.Containing(Lon, Lat, TileZoom);
    }

    // ── By id and in bounds ───────────────────────────────────────────────────

    [Fact]
    public async Task Contractor_WithAnUnscopedReadGrant_ReadsASiloFeatureByIdAndInBounds()
    {
        var host = await SiloWritesHost.GetAsync();
        var spot = Spot.New();
        var id = await SeedAsync(host, spot);
        var contractor = Contractor(scopeId: null);

        using var byId = await SendAsync(host, $"{Features}/{id}", contractor);
        var body = await byId.Content.ReadAsStringAsync();

        byId.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using (var document = JsonDocument.Parse(body))
        {
            document.RootElement.GetProperty("id").GetString().Should().Be(id);
        }

        var bounds = await BoundsIdsAsync(host, spot, contractor);
        bounds.Should().Contain(id).And.OnlyHaveUniqueItems().And.BeInAscendingOrder(StringComparer.Ordinal);
    }

    [Fact]
    public async Task Contractor_WithAScopedReadGrant_ReadsOnlyItsScope()
    {
        var host = await SiloWritesHost.GetAsync();
        var spot = Spot.New();
        var inScope = await SeedAsync(host, spot, "s1");
        var otherScope = await SeedAsync(host, spot, "s2");
        var noScope = await SeedAsync(host, spot);
        var contractor = Contractor(scopeId: "s1");

        (await StatusByIdAsync(host, inScope, contractor)).Should().Be(HttpStatusCode.OK);
        (await StatusByIdAsync(host, otherScope, contractor)).Should().Be(HttpStatusCode.NotFound, "out of scope is never a 403");
        (await StatusByIdAsync(host, noScope, contractor)).Should().Be(HttpStatusCode.NotFound);
        (await BoundsIdsAsync(host, spot, contractor)).Should().Equal(inScope);
    }

    [Theory]
    [InlineData("no grant")]
    [InlineData("a grant not listing features:read")]
    [InlineData("a grant from another organization")]
    [InlineData("an inactive grant")]
    public async Task Contractor_WithoutAReadGrantFromTheSilo_GetsA404_AndNothingInBounds(string kind)
    {
        var host = await SiloWritesHost.GetAsync();
        var spot = Spot.New();
        var id = await SeedAsync(host, spot);
        var organization = Guid.NewGuid();
        switch (kind)
        {
            case "a grant not listing features:read": Grant(organization, Silo, null, Edit); break;
            case "a grant from another organization": Grant(organization, Guid.NewGuid(), null, Read); break;
            case "an inactive grant": Grant(organization, Silo, null, Read).IsActive = false; break;
        }

        var caller = Caller(new SiloCaller(organization, [Edit]));

        (await StatusByIdAsync(host, id, caller)).Should().Be(HttpStatusCode.NotFound, kind);
        (await BoundsIdsAsync(host, spot, caller)).Should().BeEmpty(kind);
    }

    [Fact]
    public async Task Member_ReadsAsBefore_EachFeatureOnceInBounds()
    {
        var host = await SiloWritesHost.GetAsync();
        var spot = Spot.New();
        var scoped = await SeedAsync(host, spot, "s1");
        var unscoped = await SeedAsync(host, spot);
        var member = Caller(new SiloCaller(Silo, []));

        (await StatusByIdAsync(host, scoped, member)).Should().Be(HttpStatusCode.OK);
        (await StatusByIdAsync(host, unscoped, member)).Should().Be(HttpStatusCode.OK);
        (await BoundsIdsAsync(host, spot, member)).Should().BeEquivalentTo([scoped, unscoped]).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task UnknownId_IsStillA404_ForAContractorWithAGrant()
    {
        var host = await SiloWritesHost.GetAsync();

        (await StatusByIdAsync(host, Guid.NewGuid().ToString(), Contractor(scopeId: null))).Should().Be(HttpStatusCode.NotFound);
    }

    // ── Tiles ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ContractorsTile_HoldsTheGrantedFeature_UntilTheGrantIsRevoked()
    {
        var host = await SiloWritesHost.GetAsync();
        var spot = Spot.New();
        var id = await SeedAsync(host, spot);
        var organization = Guid.NewGuid();
        var grant = Grant(organization, Silo, null, Read);
        var contractor = Caller(new SiloCaller(organization, []));

        (await TileHoldsAsync(host, spot, contractor, id)).Should().BeTrue("the grant reaches the silo's feature");

        grant.IsActive = false;

        (await TileHoldsAsync(host, spot, contractor, id)).Should().BeFalse("a revoked grant must not be served from the tile cache");
    }

    [Fact]
    public async Task ContractorsTile_WithoutAGrant_LacksTheSiloFeature()
    {
        var host = await SiloWritesHost.GetAsync();
        var spot = Spot.New();
        var id = await SeedAsync(host, spot);
        var stranger = Caller(new SiloCaller(Guid.NewGuid(), []));

        (await TileHoldsAsync(host, spot, stranger, id)).Should().BeFalse();
    }

    [Fact]
    public async Task ContractorsTile_WithAScopedGrant_HoldsOnlyItsScope()
    {
        var host = await SiloWritesHost.GetAsync();
        var spot = Spot.New();
        var inScope = await SeedAsync(host, spot, "s1");
        var otherScope = await SeedAsync(host, spot, "s2");
        var contractor = Contractor(scopeId: "s1");

        var tile = await TileAsync(host, spot, contractor);

        Holds(tile, inScope).Should().BeTrue();
        Holds(tile, otherScope).Should().BeFalse();
    }

    [Fact]
    public async Task TwoCallersOfOneOrganization_WhoseReadsDiffer_NeverShareATile()
    {
        var host = await SiloWritesHost.GetAsync();
        var spot = Spot.New();
        var id = await SeedAsync(host, spot);
        var organization = Guid.NewGuid();
        Grant(organization, Silo, null, Read).RequiresScopedRole = true;
        var reader = Caller(new SiloCaller(organization, [], new Dictionary<Guid, IReadOnlyList<string>> { [Silo] = [Read] }));
        var colleague = Caller(new SiloCaller(organization, []));

        (await TileHoldsAsync(host, spot, reader, id)).Should().BeTrue("the scoped role on the silo qualifies the grant");
        (await TileHoldsAsync(host, spot, colleague, id)).Should().BeFalse(
            "the colleague holds no role on the silo, so the reader's cached tile must not be served to it");
        (await StatusByIdAsync(host, id, colleague)).Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AnOwnerWrite_AdvancesAGranteesTileVersion()
    {
        var host = await SiloWritesHost.GetAsync();
        var contractor = Contractor(scopeId: null);
        var before = await TileVersionAsync(host, contractor);

        await SeedAsync(host, Spot.New());

        var after = before;
        for (var attempt = 0; attempt < 50 && string.Equals(after, before, StringComparison.Ordinal); attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100));
            after = await TileVersionAsync(host, contractor);
        }

        after.Should().NotBe(before, "a write of the silo's features dirties its grantees' tiles");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string Caller(SiloCaller record)
    {
        var caller = "silo-reader-" + Guid.NewGuid().ToString("N");
        SiloAuthorizationService.Callers[caller] = record;
        return caller;
    }

    /// <summary>A caller of a new organization holding a grant from the silo listing <c>features:read</c>.</summary>
    private static string Contractor(string? scopeId)
    {
        var organization = Guid.NewGuid();
        Grant(organization, Silo, scopeId, Read);
        return Caller(new SiloCaller(organization, []));
    }

    private static OrganizationGrant Grant(Guid grantee, Guid resourceOrganization, string? scopeId, params string[] actions)
    {
        var grant = new OrganizationGrant
        {
            GranteeOrganizationId = grantee,
            ResourceOrganizationId = resourceOrganization,
            ResourceType = nameof(GeoFeature),
            ScopeId = scopeId,
            GrantedBy = "xd01-497-test",
            GrantedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        grant.AllowedActions.AddRange(actions);
        return SiloGrantRepository.Add(grant);
    }

    /// <summary>A shared point asset type, created through the API so every organization's catalog sees it.</summary>
    private static async Task<string> AssetTypeIdAsync(MembershipOrganizationHostContext host)
    {
        await AssetTypeLock.WaitAsync();
        try
        {
            if (_assetTypeId is { } existing) return existing;

            var type = new AssetType { Name = "Silo reads " + Guid.NewGuid().ToString("N"), Color = "#123456", AllowedGeometryType = GeometryType.Point };
            using var content = new StringContent(JsonSerializer.Serialize(type, Web), Encoding.UTF8, "application/json");
            using var created = await SendAsync(host, "/api/geoassets/asset-types", Caller(new SiloCaller(Silo, [Edit])), HttpMethod.Post, content);
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            return _assetTypeId = type.Id.ToString();
        }
        finally
        {
            AssetTypeLock.Release();
        }
    }

    /// <summary>A silo feature near <paramref name="spot"/>, written by a member; its id.</summary>
    private static async Task<string> SeedAsync(MembershipOrganizationHostContext host, Spot spot, string? scopeId = null)
    {
        var id = Guid.NewGuid().ToString();
        var offset = RandomNumberGenerator.GetInt32(1, 100) / 1_000_000.0;
        var feature = new GeoFeature
        {
            Id = id,
            Geometry = new GeoPoint(spot.Lon + offset, spot.Lat + offset),
            Properties = new GeoFeatureProperties { Name = "Silo read " + id, AssetTypeId = await AssetTypeIdAsync(host) },
        };
        if (scopeId is not null) feature.Properties.CustomAttributes["scopeId"] = scopeId;

        using var content = new StringContent(GeoJsonSerializer.SerializeFeature(feature), Encoding.UTF8, "application/json");
        using var created = await SendAsync(host, Features, Caller(new SiloCaller(Silo, [Edit])), HttpMethod.Post, content);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return id;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        MembershipOrganizationHostContext host, string url, string caller, HttpMethod? method = null, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, new Uri(url, UriKind.Relative)) { Content = content };
        request.Headers.Add(MembershipAuthenticationHandler.CallerHeader, caller);
        return await host.Client.SendAsync(request);
    }

    private static async Task<HttpStatusCode> StatusByIdAsync(MembershipOrganizationHostContext host, string id, string caller)
    {
        using var response = await SendAsync(host, $"{Features}/{id}", caller);
        return response.StatusCode;
    }

    private static async Task<string[]> BoundsIdsAsync(MembershipOrganizationHostContext host, Spot spot, string caller)
    {
        using var response = await SendAsync(host, $"{Features}/bounds?{spot.BoundsQuery}", caller);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        return [.. document.RootElement.EnumerateArray().Select(f => f.GetProperty("id").GetString()!)];
    }

    private static async Task<string> TileVersionAsync(MembershipOrganizationHostContext host, string caller)
    {
        using var response = await SendAsync(host, "/tiles/style.json", caller);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("metadata").GetProperty("geoassets:version").GetString()!;
    }

    /// <summary>The caller's MVT tile of the asset type at <paramref name="spot"/> (uncompressed: no <c>Accept-Encoding</c>); empty for a 204.</summary>
    private static async Task<byte[]> TileAsync(MembershipOrganizationHostContext host, Spot spot, string caller)
    {
        var version = await TileVersionAsync(host, caller);
        var tile = spot.Tile;
        using var response = await SendAsync(host, $"/tiles/{await AssetTypeIdAsync(host)}/{version}/{TileZoom}/{tile.X}/{tile.Y}.mvt", caller);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        response.StatusCode.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.NoContent], Encoding.UTF8.GetString(bytes));
        response.Content.Headers.ContentEncoding.Should().BeEmpty();
        return bytes;
    }

    private static async Task<bool> TileHoldsAsync(MembershipOrganizationHostContext host, Spot spot, string caller, string id) =>
        Holds(await TileAsync(host, spot, caller), id);

    /// <summary>Whether the MVT carries <paramref name="id"/> (its <c>id</c> property's string value, UTF-8).</summary>
    private static bool Holds(byte[] tile, string id) => tile.AsSpan().IndexOf(Encoding.UTF8.GetBytes(id)) >= 0;
}
