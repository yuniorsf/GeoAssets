using System.Reflection;
using GeoAssets.IpBilling.Persistence;
using GeoAssets.Testing.Postgres;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.IpBilling.EFCore.Tests;

/// <summary>
/// The databases of the XD01-395 classes that need the real provider, on the shared PostGIS server (XD01-525,
/// <see cref="SharedPostgis"/>; a Testcontainers port is random — never the local compose stack's): for a migration test a
/// freshly-named database nothing has created yet, otherwise a copy of the migrated <see cref="Schema"/>.
/// </summary>
internal static class IpBillingPostgres
{
    private const string MigrationsAssembly = "GeoAssets.IpBilling.Server";

    /// <summary>A database migrated to the head of <see cref="IpBillingDbContext"/>'s chain.</summary>
    private static readonly DatabaseTemplate Schema = new("ipbilling", async connectionString =>
    {
        await using var db = Context(connectionString);
        await db.Database.MigrateAsync();
    }, [typeof(IpBillingDbContext).Assembly, Assembly.Load(MigrationsAssembly)]);

    /// <summary>A context on a database that does not exist yet; <c>MigrateAsync</c> creates it.</summary>
    public static async Task<IpBillingDbContext> NewContextOnNewDatabaseAsync() =>
        Context((await SharedPostgis.GetServerAsync()).ConnectionStringFor(PostgisServer.NewDatabaseName("ipbilling_grant")));

    /// <summary>A context on a new copy of the migrated <see cref="Schema"/>.</summary>
    public static async Task<IpBillingDbContext> NewContextOnMigratedDatabaseAsync() =>
        Context(await NewMigratedDatabaseAsync());

    /// <summary>A new copy of the migrated <see cref="Schema"/>; returns its connection string, for <see cref="NewContext"/>.</summary>
    public static async Task<string> NewMigratedDatabaseAsync() =>
        (await (await SharedPostgis.GetServerAsync()).CreateDatabaseAsync("ipbilling_grant", Schema)).ConnectionString;

    /// <summary>A context on <paramref name="connectionString"/>'s database.</summary>
    public static IpBillingDbContext NewContext(string connectionString) => Context(connectionString);

    private static IpBillingDbContext Context(string connectionString) =>
        new(new DbContextOptionsBuilder<IpBillingDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(MigrationsAssembly))
            .Options);
}
