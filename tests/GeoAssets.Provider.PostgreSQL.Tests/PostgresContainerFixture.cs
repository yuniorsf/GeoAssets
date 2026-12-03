using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Testing.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// The collection's database (XD01-525): a copy of <see cref="GeoAssetsSchema"/> — <see cref="GeoAssetsDbContext"/>'s whole
/// migration chain, whose <c>InitialCreate</c> runs <c>CREATE EXTENSION postgis</c> — on the shared PostGIS server
/// (<see cref="SharedPostgis"/>). Shared across the collection because migrating is the expensive part; individual tests
/// are responsible for their own row-level isolation (e.g. truncating <c>geo_entity</c> before seeding).
/// </summary>
public sealed class PostgresContainerFixture : PostgisDatabaseFixture
{
    /// <summary>A database migrated to the head of <see cref="GeoAssetsDbContext"/>'s chain.</summary>
    public static readonly DatabaseTemplate GeoAssetsSchema = new("provider-geoassets", async connectionString =>
    {
        await using var db = new GeoAssetsDbContext(CreateOptions(connectionString));
        await db.Database.MigrateAsync();
    }, typeof(GeoAssetsDbContext));

    protected override DatabaseTemplate Template => GeoAssetsSchema;

    protected override string DatabasePrefix => "provider";

    public DbContextOptions<GeoAssetsDbContext> CreateOptions() => CreateOptions(ConnectionString);

    private static DbContextOptions<GeoAssetsDbContext> CreateOptions(string connectionString) =>
        new DbContextOptionsBuilder<GeoAssetsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.UseNetTopologySuite())
            .Options;
}
