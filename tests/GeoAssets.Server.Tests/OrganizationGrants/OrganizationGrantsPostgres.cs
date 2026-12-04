using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Testing.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.Server.Tests.OrganizationGrants;

/// <summary>
/// Databases of their own for the XD01-394 grant tests and the kernel's PostGIS tests, on the shared PostGIS server
/// (XD01-525, <see cref="SharedPostgis"/>), each dropped by the <see cref="TrackedDatabases"/> of the test or class that made it
/// (XD01-564): empty ones, so tests neither share rows nor a migration state, or copies of a
/// migrated template. Every connection string is unpooled: the concurrency tests open 16 connections at once and must not
/// leave idle ones behind on the one server all the tests share.
/// </summary>
internal static class OrganizationGrantsPostgres
{
    /// <summary>A database migrated to the head of the kernel's <see cref="GeoIdentityDbContext"/> chain.</summary>
    private static readonly DatabaseTemplate IdentitySchema = new("server-identity", async connectionString =>
    {
        await using var db = NewContext(connectionString);
        await db.Database.MigrateAsync();
    }, typeof(GeoIdentityDbContext), typeof(HttpTenantContext));

    /// <summary>A database migrated to the head of <see cref="GeoAssetsDbContext"/>'s chain.</summary>
    private static readonly DatabaseTemplate GeoAssetsSchema = new("server-geoassets", async connectionString =>
    {
        await using var db = new GeoAssetsDbContext(new DbContextOptionsBuilder<GeoAssetsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.UseNetTopologySuite())
            .Options);
        await db.Database.MigrateAsync();
    }, typeof(GeoAssetsDbContext));

    /// <summary>Creates an empty database, dropped with <paramref name="databases"/>, and returns its connection string.</summary>
    public static async Task<string> CreateDatabaseAsync(TrackedDatabases databases) =>
        (await databases.CreateAsync("grants")).UnpooledConnectionString;

    /// <summary>A database migrated to the head of the kernel's <see cref="GeoIdentityDbContext"/> chain, dropped with <paramref name="databases"/>.</summary>
    public static async Task<string> CreateMigratedDatabaseAsync(TrackedDatabases databases) =>
        (await databases.CreateAsync("grants", IdentitySchema)).UnpooledConnectionString;

    /// <summary>A database migrated to the head of <see cref="GeoAssetsDbContext"/>'s chain, dropped with <paramref name="databases"/>.</summary>
    public static async Task<string> CreateGeoAssetsDatabaseAsync(TrackedDatabases databases) =>
        (await databases.CreateAsync("geoassets", GeoAssetsSchema)).UnpooledConnectionString;

    public static GeoIdentityDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<GeoIdentityDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly("GeoAssets.Server"))
            .Options);
}
