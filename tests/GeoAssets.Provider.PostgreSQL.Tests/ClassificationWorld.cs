using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// Data for the attribute classification tests (XD01-502): a fresh point asset type (<see cref="AssetTypeId"/>) and a
/// second one (<see cref="OtherAssetTypeId"/>) whose features carry the same fields, so a classification is isolated to
/// its own type on the collection's shared database; organizations A, B and C of the read-grant tests. Features are
/// queued by <see cref="Add"/>/<see cref="AddOther"/> and written by <see cref="WriteAsync"/> through
/// <see cref="PostgresAssetProvider"/> (so <c>geo_entity_attribute</c> indexes each <c>scopeId</c>).
/// <see cref="DisposeAsync"/> removes exactly the rows this world inserted.
/// </summary>
internal sealed class ClassificationWorld : IAsyncDisposable
{
    public const string ScopeKey = "scopeId";

    private readonly PostgresContainerFixture _fixture;
    private readonly List<GeoFeature> _pending = [];
    private readonly List<string> _featureIds = [];
    private readonly List<Guid> _assetTypeIds = [];
    private bool _typesWritten;

    public ClassificationWorld(PostgresContainerFixture fixture)
    {
        _fixture = fixture;
        var type = new AssetType { Name = $"classify-{Guid.NewGuid():N}", Color = "#123456", AllowedGeometryType = GeometryType.Point };
        var other = new AssetType { Name = $"classify-other-{Guid.NewGuid():N}", Color = "#654321", AllowedGeometryType = GeometryType.Point };
        _assetTypeIds.Add(type.Id);
        _assetTypeIds.Add(other.Id);
        AssetTypeId = type.Id.ToString();
        OtherAssetTypeId = other.Id.ToString();
        Types = [type, other];
    }

    public string AssetTypeId { get; }

    public string OtherAssetTypeId { get; }

    public Guid OrgA { get; } = Guid.NewGuid();

    public Guid OrgB { get; } = Guid.NewGuid();

    public Guid OrgC { get; } = Guid.NewGuid();

    private IReadOnlyList<AssetType> Types { get; }

    /// <summary>Queues a feature of <see cref="AssetTypeId"/> owned by <paramref name="organization"/> with <paramref name="attributes"/>.</summary>
    public ClassificationWorld Add(Guid organization, params (string Key, string Value)[] attributes) =>
        Queue(AssetTypeId, organization, attributes);

    /// <summary>Queues one feature of <see cref="AssetTypeId"/> per value of <paramref name="field"/>, all owned by <paramref name="organization"/>.</summary>
    public ClassificationWorld AddValues(Guid organization, string field, params string[] values)
    {
        foreach (var value in values) Queue(AssetTypeId, organization, [(field, value)]);
        return this;
    }

    /// <summary>Queues a feature of <see cref="OtherAssetTypeId"/>.</summary>
    public ClassificationWorld AddOther(Guid organization, params (string Key, string Value)[] attributes) =>
        Queue(OtherAssetTypeId, organization, attributes);

    /// <summary>Writes the asset types (once) and the queued features.</summary>
    public async Task<ClassificationWorld> WriteAsync()
    {
        var options = _fixture.CreateOptions();
        var provider = new PostgresAssetProvider(
            new GeoAssetsDbContext(options), options, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System);
        await using (provider)
        {
            if (!_typesWritten)
            {
                foreach (var type in Types) provider.AddAssetType(type);
                _typesWritten = true;
            }

            if (_pending.Count > 0) provider.AddRange([.. _pending]);
            _pending.Clear();
        }

        return this;
    }

    private ClassificationWorld Queue(string assetTypeId, Guid organization, (string Key, string Value)[] attributes)
    {
        var id = $"cls-{Guid.NewGuid():N}"[..30];
        _featureIds.Add(id);
        _pending.Add(new GeoFeature
        {
            Id = id,
            Geometry = new GeoPoint(-38.5 + (_featureIds.Count * 0.0001), -12.9),
            Properties = new GeoFeatureProperties
            {
                Name = $"name {id}",
                AssetTypeId = assetTypeId,
                OrganizationId = organization,
                CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                CustomAttributes = attributes.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal),
            },
        });
        return this;
    }

    public async ValueTask DisposeAsync()
    {
        await using var db = new GeoAssetsDbContext(_fixture.CreateOptions());
        await db.GeoEntities.IgnoreQueryFilters().Where(e => _featureIds.Contains(e.Id)).ExecuteDeleteAsync();
        await db.AssetTypes.Where(t => _assetTypeIds.Contains(t.Id)).ExecuteDeleteAsync();
    }
}
