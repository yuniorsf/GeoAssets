using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Provider.PostgreSQL.Repositories;
using GeoAssets.Server.Tests.OrganizationGrants;
using GeoAssets.Testing.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace GeoAssets.Server.Tests.FeatureCaches;

/// <summary>
/// The GeoAssets databases of the XD01-508 replica tests: a database of its own on the shared PostGIS server
/// (<see cref="OrganizationGrantsPostgres"/>) copied from the production chain's template — <c>LISTEN</c>/<c>NOTIFY</c> is per
/// database, so no other test hears its announcements — and the seeding, direct SQL and feature helpers its tests share.
/// Seeding and direct SQL announce nothing.
/// </summary>
internal static class FeatureCacheDatabase
{
    private static readonly DateTime SeedTime = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static async Task<string> CreateAsync(TrackedDatabases databases)
    {
        var connectionString = await OrganizationGrantsPostgres.CreateGeoAssetsDatabaseAsync(databases);
        await using var db = new GeoAssetsDbContext(Options(connectionString));
        await db.Database.MigrateAsync();
        return connectionString;
    }

    public static DbContextOptions<GeoAssetsDbContext> Options(string connectionString) =>
        new DbContextOptionsBuilder<GeoAssetsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.UseNetTopologySuite())
            .Options;

    /// <summary>A fresh feature id within <c>geo_entity</c>'s 36 characters.</summary>
    public static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..30];

    public static GeoFeature Feature(string id, Guid organizationId, double lon = -38.5, double lat = -12.9, string? name = null) => new()
    {
        Id = id,
        Geometry = new GeoPoint(lon, lat),
        Properties = new GeoFeatureProperties
        {
            Name = name ?? id,
            AssetTypeId = "replica-pole",
            OrganizationId = organizationId,
            CreatedAt = SeedTime,
            UpdatedAt = SeedTime,
            CustomAttributes = new Dictionary<string, string>(StringComparer.Ordinal) { ["plate"] = "P-" + id },
        },
    };

    /// <summary><paramref name="feature"/> moved to (<paramref name="lon"/>, <paramref name="lat"/>), with <c>status</c> = <paramref name="status"/>.</summary>
    public static GeoFeature Moved(GeoFeature feature, double lon, double lat, string status)
    {
        var moved = Feature(feature.Id, feature.Properties.OrganizationId, lon, lat, feature.Properties.Name);
        moved.Properties.CustomAttributes["status"] = status;
        return moved;
    }

    public static async Task SeedAsync(string connectionString, params GeoFeature[] features)
    {
        var options = Options(connectionString);
        await using var provider = new PostgresAssetProvider(
            new GeoAssetsDbContext(options), options, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System);
        provider.AddRange(features);
    }

    public static async Task<string> NewPointTypeAsync(string connectionString)
    {
        var type = new AssetType { Id = Guid.NewGuid(), Name = "replica-" + Guid.NewGuid().ToString("N"), AllowedGeometryType = GeometryType.Point };
        var options = Options(connectionString);
        await using var provider = new PostgresAssetProvider(
            new GeoAssetsDbContext(options), options, NullLogger<PostgresAssetProvider>.Instance, TimeProvider.System);
        provider.AddAssetType(type);
        return type.Id.ToString();
    }

    /// <summary>Renames a row in SQL, whatever its organization — a change no replica announces.</summary>
    public static async Task RenameDirectAsync(string connectionString, string id, string name)
    {
        await using var db = new GeoAssetsDbContext(Options(connectionString));
        await db.GeoEntities.IgnoreQueryFilters()
            .Where(row => row.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Name, name));
    }

    /// <summary>Sends <paramref name="payload"/> on the announcements' channel, as a raw <c>NOTIFY</c>.</summary>
    public static async Task NotifyAsync(string connectionString, string payload)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT pg_notify(@channel, @payload)", connection);
        command.Parameters.AddWithValue("channel", FeatureWriteNotifications.Channel);
        command.Parameters.AddWithValue("payload", payload);
        await command.ExecuteNonQueryAsync();
    }
}
