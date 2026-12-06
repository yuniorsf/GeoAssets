using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Server.Tests.MembershipOrganization;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace GeoAssets.Server.Tests.SiloWrites;

/// <summary>
/// XD01-601 (F3 of the XD01-558 rehearsal) on the real kernel host configured as a distributor silo and connecting as a
/// role that is neither a superuser nor the tables' owner and has <c>NOBYPASSRLS</c> (<see cref="NonOwnerRoleSiloHost"/>):
/// every read and write below goes through row-level security. The silo's members write and read their features; the
/// shared mutation batch writes a shared feature every organization reads; a caller of another organization reads,
/// through an <c>OrganizationGrant</c> with <c>features:read</c> (XD01-497), all of the silo's features or only its grant's
/// <c>scopeId</c> rows — by id, in <c>GET /features/bounds</c> and in its MVT tile — and without a grant none of them; and
/// the tile cell compaction folds the silo's changes. Each test writes at a random spot of its own.
/// </summary>
[Collection(NonOwnerRoleSiloHost.CollectionName)]
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class NonOwnerRoleSiloEndpointTests
{
    private const string Features = "/api/geoassets/features";
    private const string MutationBatches = "/api/geoassets/mutation-batches";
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

    [Fact]
    public async Task TheHost_ConnectsAsARoleThatNeitherOwnsTheTablesNorBypassesRowLevelSecurity()
    {
        var host = await NonOwnerRoleSiloHost.GetAsync();

        await using var connection = new NpgsqlConnection(host.AppConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT r.rolsuper OR r.rolbypassrls OR EXISTS (SELECT 1 FROM pg_tables t WHERE t.tableowner = current_user)
            FROM pg_roles r WHERE r.rolname = current_user
            """, connection);

        ((bool)(await command.ExecuteScalarAsync())!).Should().BeFalse();
    }

    [Fact]
    public async Task Member_WritesItsFeature_AndReadsItByIdInBoundsAndInItsTile()
    {
        var host = await NonOwnerRoleSiloHost.GetAsync();
        var spot = Spot.New();
        var id = await SeedAsync(host, spot);
        var member = Caller(new SiloCaller(Silo, []));

        (await StatusByIdAsync(host, id, member)).Should().Be(HttpStatusCode.OK);
        (await BoundsIdsAsync(host, spot, member)).Should().Equal(id);
        (await TileHoldsAsync(host, spot, member, id)).Should().BeTrue();
    }

    [Fact]
    public async Task TheSharedMutationBatch_WritesASharedFeature_ThatEveryOrganizationReads()
    {
        var host = await NonOwnerRoleSiloHost.GetAsync();
        var spot = Spot.New();
        var id = Guid.NewGuid().ToString();

        using (var applied = await PostBatchAsync(host, Caller(new SiloCaller(null, [Edit])), Upsert(id, await AssetTypeIdAsync(host), spot)))
        {
            applied.StatusCode.Should().Be(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        }

        (await OrganizationOfAsync(host, id)).Should().Be(Guid.Empty, "a batch naming no organization writes the shared catalog");
        foreach (var caller in new[] { Caller(new SiloCaller(Silo, [])), Caller(new SiloCaller(Guid.NewGuid(), [])) })
        {
            (await StatusByIdAsync(host, id, caller)).Should().Be(HttpStatusCode.OK, "a shared feature is every organization's to read");
            (await BoundsIdsAsync(host, spot, caller)).Should().Contain(id);
            (await TileHoldsAsync(host, spot, caller, id)).Should().BeTrue();
        }
    }

    [Fact]
    public async Task Contractor_WithAnUnscopedReadGrant_ReadsTheSilosFeatures()
    {
        var host = await NonOwnerRoleSiloHost.GetAsync();
        var spot = Spot.New();
        var scoped = await SeedAsync(host, spot, "s1");
        var unscoped = await SeedAsync(host, spot);
        var contractor = Contractor(scopeId: null);

        (await StatusByIdAsync(host, scoped, contractor)).Should().Be(HttpStatusCode.OK);
        (await StatusByIdAsync(host, unscoped, contractor)).Should().Be(HttpStatusCode.OK);
        (await BoundsIdsAsync(host, spot, contractor)).Should().BeEquivalentTo([scoped, unscoped]);
        var tile = await TileAsync(host, spot, contractor);
        Holds(tile, scoped).Should().BeTrue();
        Holds(tile, unscoped).Should().BeTrue();
    }

    [Fact]
    public async Task Contractor_WithAScopedReadGrant_ReadsExactlyItsScope()
    {
        var host = await NonOwnerRoleSiloHost.GetAsync();
        var spot = Spot.New();
        var inScope = await SeedAsync(host, spot, "s1");
        var otherScope = await SeedAsync(host, spot, "s2");
        var noScope = await SeedAsync(host, spot);
        var contractor = Contractor(scopeId: "s1");

        (await StatusByIdAsync(host, inScope, contractor)).Should().Be(HttpStatusCode.OK);
        (await StatusByIdAsync(host, otherScope, contractor)).Should().Be(HttpStatusCode.NotFound);
        (await StatusByIdAsync(host, noScope, contractor)).Should().Be(HttpStatusCode.NotFound);
        (await BoundsIdsAsync(host, spot, contractor)).Should().Equal(inScope);
        var tile = await TileAsync(host, spot, contractor);
        Holds(tile, inScope).Should().BeTrue();
        Holds(tile, otherScope).Should().BeFalse();
        Holds(tile, noScope).Should().BeFalse();
    }

    [Fact]
    public async Task Stranger_WithoutAGrant_ReadsNoneOfTheSilosFeatures()
    {
        var host = await NonOwnerRoleSiloHost.GetAsync();
        var spot = Spot.New();
        var id = await SeedAsync(host, spot);
        var stranger = Caller(new SiloCaller(Guid.NewGuid(), []));

        (await StatusByIdAsync(host, id, stranger)).Should().Be(HttpStatusCode.NotFound);
        (await BoundsIdsAsync(host, spot, stranger)).Should().BeEmpty();
        (await TileHoldsAsync(host, spot, stranger, id)).Should().BeFalse();
    }

    [Fact]
    public async Task TheCompaction_FoldsTheSilosChanges()
    {
        var host = await NonOwnerRoleSiloHost.GetAsync();
        await SeedAsync(host, Spot.New());
        var compaction = host.Services.GetRequiredService<ITileCellCompaction>();

        // The host's own compactor folds every few seconds too; either way nothing of the silo is left pending.
        for (var round = 0; round < 100 && await compaction.CompactAsync(CancellationToken.None) > 0; round++)
        {
        }

        await using var owner = new NpgsqlConnection(host.ConnectionString);
        await owner.OpenAsync();
        (await SiloCountAsync(new NpgsqlCommand("""SELECT count(*) FROM geo_entity_tile_cell_change WHERE "OrganizationId" = @org""", owner)))
            .Should().Be(0);
        (await SiloCountAsync(new NpgsqlCommand("""SELECT count(*) FROM geo_entity_tile_cell WHERE "OrganizationId" = @org AND "Count" > 0""", owner)))
            .Should().BeGreaterThan(0);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string Caller(SiloCaller record)
    {
        var caller = "xd601-" + Guid.NewGuid().ToString("N");
        SiloAuthorizationService.Callers[caller] = record;
        return caller;
    }

    /// <summary>A caller of a new organization holding a grant from the silo listing <c>features:read</c>.</summary>
    private static string Contractor(string? scopeId)
    {
        var organization = Guid.NewGuid();
        var grant = new OrganizationGrant
        {
            GranteeOrganizationId = organization,
            ResourceOrganizationId = Silo,
            ResourceType = nameof(GeoFeature),
            ScopeId = scopeId,
            GrantedBy = "xd01-601-test",
            GrantedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        grant.AllowedActions.Add(Read);
        SiloGrantRepository.Add(grant);
        return Caller(new SiloCaller(organization, []));
    }

    /// <summary>A shared point asset type, created through the API — by the tenantless shared catalog.</summary>
    private static async Task<string> AssetTypeIdAsync(NonOwnerRoleSiloHostContext host)
    {
        await AssetTypeLock.WaitAsync();
        try
        {
            if (_assetTypeId is { } existing) return existing;

            var type = new AssetType { Name = "XD01-601 " + Guid.NewGuid().ToString("N"), Color = "#123456", AllowedGeometryType = GeometryType.Point };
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
    private static async Task<string> SeedAsync(NonOwnerRoleSiloHostContext host, Spot spot, string? scopeId = null)
    {
        var id = Guid.NewGuid().ToString();
        var offset = RandomNumberGenerator.GetInt32(1, 100) / 1_000_000.0;
        var feature = new GeoFeature
        {
            Id = id,
            Geometry = new GeoPoint(spot.Lon + offset, spot.Lat + offset),
            Properties = new GeoFeatureProperties { Name = "XD01-601 " + id, AssetTypeId = await AssetTypeIdAsync(host) },
        };
        if (scopeId is not null) feature.Properties.CustomAttributes["scopeId"] = scopeId;

        using var content = new StringContent(GeoJsonSerializer.SerializeFeature(feature), Encoding.UTF8, "application/json");
        using var created = await SendAsync(host, Features, Caller(new SiloCaller(Silo, [Edit])), HttpMethod.Post, content);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        (await OrganizationOfAsync(host, id)).Should().Be(Silo);
        return id;
    }

    private static AssetFeatureMutationItem Upsert(string id, string assetTypeId, Spot spot) =>
        new(id, AssetMutationKind.UpsertFeature, "XD01-601 shared " + id, assetTypeId, string.Empty, string.Empty,
            AssetGeometrySnapshot.Point(spot.Lon, spot.Lat), [], new Dictionary<string, string>(StringComparer.Ordinal));

    private static async Task<HttpResponseMessage> PostBatchAsync(NonOwnerRoleSiloHostContext host, string caller, params AssetFeatureMutationItem[] mutations)
    {
        var batch = new AssetMutationBatchRequestedEvent(
            BatchId: Guid.NewGuid(),
            CatalogInstanceId: "primary",
            OrganizationId: Guid.Empty,
            RequestedByService: "xd01-601-tests",
            PerformedByUserId: "xd01-601-user",
            SourceOrderId: null,
            SourceOrderTypeId: null,
            ScopeId: null,
            Mutations: mutations,
            RequestedAtUtc: new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        using var content = JsonContent.Create(batch, options: GeoJsonSerializer.CompactOptions);
        return await SendAsync(host, MutationBatches, caller, HttpMethod.Post, content);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        NonOwnerRoleSiloHostContext host, string url, string caller, HttpMethod? method = null, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, new Uri(url, UriKind.Relative)) { Content = content };
        request.Headers.Add(MembershipAuthenticationHandler.CallerHeader, caller);
        return await host.Client.SendAsync(request);
    }

    private static async Task<HttpStatusCode> StatusByIdAsync(NonOwnerRoleSiloHostContext host, string id, string caller)
    {
        using var response = await SendAsync(host, $"{Features}/{id}", caller);
        return response.StatusCode;
    }

    private static async Task<string[]> BoundsIdsAsync(NonOwnerRoleSiloHostContext host, Spot spot, string caller)
    {
        using var response = await SendAsync(host, $"{Features}/bounds?{spot.BoundsQuery}", caller);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        return [.. document.RootElement.EnumerateArray().Select(f => f.GetProperty("id").GetString()!)];
    }

    /// <summary>The caller's MVT tile of the asset type at <paramref name="spot"/> (uncompressed); empty for a 204.</summary>
    private static async Task<byte[]> TileAsync(NonOwnerRoleSiloHostContext host, Spot spot, string caller)
    {
        string version;
        using (var style = await SendAsync(host, "/tiles/style.json", caller))
        {
            var body = await style.Content.ReadAsStringAsync();
            style.StatusCode.Should().Be(HttpStatusCode.OK, body);
            using var document = JsonDocument.Parse(body);
            version = document.RootElement.GetProperty("metadata").GetProperty("geoassets:version").GetString()!;
        }

        var tile = spot.Tile;
        using var response = await SendAsync(host, $"/tiles/{await AssetTypeIdAsync(host)}/{version}/{TileZoom}/{tile.X}/{tile.Y}.mvt", caller);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        response.StatusCode.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.NoContent], Encoding.UTF8.GetString(bytes));
        return bytes;
    }

    private static async Task<bool> TileHoldsAsync(NonOwnerRoleSiloHostContext host, Spot spot, string caller, string id) =>
        Holds(await TileAsync(host, spot, caller), id);

    /// <summary>Whether the MVT carries <paramref name="id"/> (its <c>id</c> property's string value, UTF-8).</summary>
    private static bool Holds(byte[] tile, string id) => tile.AsSpan().IndexOf(Encoding.UTF8.GetBytes(id)) >= 0;

    private static async Task<Guid?> OrganizationOfAsync(NonOwnerRoleSiloHostContext host, string id)
    {
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""SELECT "OrganizationId" FROM geo_entity WHERE "Id" = @id""", connection);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync() as Guid?;
    }

    private static async Task<long> SiloCountAsync(NpgsqlCommand command)
    {
        await using (command)
        {
            command.Parameters.AddWithValue("org", Silo);
            return (long)(await command.ExecuteScalarAsync())!;
        }
    }
}
