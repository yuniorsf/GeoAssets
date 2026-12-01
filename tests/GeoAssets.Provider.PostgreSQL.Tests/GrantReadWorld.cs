using System.Security.Cryptography;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// Data for the read-grant tests (XD01-497), all near the center of one random zoom-<see cref="Zoom"/> tile
/// (<see cref="Tile"/>): the caller's organization A, organizations B and C (each with a feature of scope <c>s1</c>, one of
/// scope <c>s2</c> and one without a scope; B also one carrying <c>s1</c> under another attribute key) and the shared
/// owner, all of one shared point type. Written through <see cref="PostgresAssetProvider"/>, so
/// <c>geo_entity_attribute</c> indexes each <c>scopeId</c>. <see cref="Styling"/> is that provider, kept open as the
/// render query's catalog. <see cref="DisposeAsync"/> removes exactly the rows this world inserted.
/// </summary>
internal sealed class GrantReadWorld : IAsyncDisposable
{
    public const int Zoom = 14;

    public const string ScopeKey = "scopeId";

    private readonly PostgresContainerFixture _fixture;
    private readonly List<string> _featureIds = [];
    private PostgresAssetProvider? _styling;
    private Guid _assetTypeId;
    private int _placed;

    private GrantReadWorld(PostgresContainerFixture fixture)
    {
        _fixture = fixture;
        Tile = TileAddress.Containing(RandomNumberGenerator.GetInt32(-170, 170) + 0.5, RandomNumberGenerator.GetInt32(-60, 60) + 0.5, Zoom);
        var box = Tile.Envelope4326;
        CenterLon = (box.MinLon + box.MaxLon) / 2;
        CenterLat = (box.MinLat + box.MaxLat) / 2;
        Step = (box.MaxLat - box.MinLat) / 20;
    }

    public TileAddress Tile { get; }

    public double CenterLon { get; }

    public double CenterLat { get; }

    public double Step { get; }

    /// <summary>The tile's box, holding every feature of this world.</summary>
    public BoundingBox Whole => Tile.Envelope4326;

    public Guid OrgA { get; } = Guid.NewGuid();

    public Guid OrgB { get; } = Guid.NewGuid();

    public Guid OrgC { get; } = Guid.NewGuid();

    public string Poles => _assetTypeId.ToString();

    public PostgresAssetProvider Styling => _styling!;

    public string OwnA { get; private set; } = string.Empty;

    /// <summary>Organization A's feature of scope <c>s1</c>: a grant on the caller's own organization never narrows it.</summary>
    public string OwnAS1 { get; private set; } = string.Empty;

    public string Shared { get; private set; } = string.Empty;

    public string BS1 { get; private set; } = string.Empty;

    public string BS2 { get; private set; } = string.Empty;

    public string BUnscoped { get; private set; } = string.Empty;

    /// <summary>Organization B's feature carrying <c>s1</c> under another attribute key — never of scope <c>s1</c>.</summary>
    public string BOtherKeyS1 { get; private set; } = string.Empty;

    public string CS1 { get; private set; } = string.Empty;

    public string CS2 { get; private set; } = string.Empty;

    public string CUnscoped { get; private set; } = string.Empty;

    /// <summary>What organization A reads without a grant.</summary>
    public IReadOnlyList<string> OwnAndShared => [OwnA, OwnAS1, Shared];

    /// <summary>Every feature of organization B.</summary>
    public IReadOnlyList<string> AllOfB => [BS1, BS2, BUnscoped, BOtherKeyS1];

    public static Task<GrantReadWorld> SeedAsync(PostgresContainerFixture fixture)
    {
        var world = new GrantReadWorld(fixture);
        world.SeedRows();
        return Task.FromResult(world);
    }

    public TileRequest Request() => new(new TileLayerSet("test", [Poles]), Tile);

    private string NewId(string prefix)
    {
        var id = $"{prefix}-{Guid.NewGuid():N}"[..30];
        _featureIds.Add(id);
        return id;
    }

    /// <summary>A feature at the next free spot of a 7 × 7 grid around the tile's center (a step apart).</summary>
    private GeoFeature Feature(string id, Guid organizationId, params (string Key, string Value)[] attributes)
    {
        var spot = _placed++;
        var dx = (spot % 7) - 3;
        var dy = (spot / 7) - 3;
        return new GeoFeature
        {
            Id = id,
            Geometry = new GeoPoint(CenterLon + (dx * Step), CenterLat + (dy * Step)),
            Properties = new GeoFeatureProperties
            {
                Name = $"name {id}",
                Description = $"description {id}",
                AssetTypeId = Poles,
                OrganizationId = organizationId,
                CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                CustomAttributes = attributes.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal),
            },
        };
    }

    private void SeedRows()
    {
        var options = _fixture.CreateOptions();
        _styling = new PostgresAssetProvider(
            new GeoAssetsDbContext(options), options, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System);

        var type = new AssetType { Name = $"grants-poles-{Guid.NewGuid():N}", Color = "#654321", AllowedGeometryType = GeometryType.Point };
        _assetTypeId = type.Id;
        _styling.AddAssetType(type);

        OwnA = NewId("own-a");
        OwnAS1 = NewId("own-a-s1");
        Shared = NewId("shared");
        BS1 = NewId("b-s1");
        BS2 = NewId("b-s2");
        BUnscoped = NewId("b-none");
        BOtherKeyS1 = NewId("b-zone");
        CS1 = NewId("c-s1");
        CS2 = NewId("c-s2");
        CUnscoped = NewId("c-none");

        _styling.AddRange(
        [
            Feature(OwnA, OrgA),
            Feature(OwnAS1, OrgA, (ScopeKey, "s1")),
            Feature(Shared, Guid.Empty),
            Feature(BS1, OrgB, (ScopeKey, "s1")),
            Feature(BS2, OrgB, (ScopeKey, "s2")),
            Feature(BUnscoped, OrgB),
            Feature(BOtherKeyS1, OrgB, ("zone", "s1")),
            Feature(CS1, OrgC, (ScopeKey, "s1")),
            Feature(CS2, OrgC, (ScopeKey, "s2")),
            Feature(CUnscoped, OrgC),
        ]);
    }

    public async ValueTask DisposeAsync()
    {
        if (_styling is not null)
            await _styling.DisposeAsync();

        await using var db = new GeoAssetsDbContext(_fixture.CreateOptions());
        await db.GeoEntities.IgnoreQueryFilters().Where(e => _featureIds.Contains(e.Id)).ExecuteDeleteAsync();
        await db.AssetTypes.Where(t => t.Id == _assetTypeId).ExecuteDeleteAsync();
    }
}
