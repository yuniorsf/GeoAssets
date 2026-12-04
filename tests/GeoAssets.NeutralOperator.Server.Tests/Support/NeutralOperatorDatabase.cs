using System.Reflection;
using GeoAssets.NeutralOperator.Persistence;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GeoAssets.NeutralOperator.Server.Tests.Support;

/// <summary>
/// The suite's databases on the shared PostGIS server (XD01-525, <see cref="SharedPostgis"/>; never connects anywhere else):
/// a template carrying both migration chains the NeutralOperator host owns — the host's <c>ServiceOrderDbContext</c> chain
/// (assembly <c>GeoAssets.NeutralOperator.Server</c>), then <c>NeutralOperatorDbContext</c>'s — and a copy of it for each
/// test, so a test starts on a fully migrated database of its own in milliseconds.
/// </summary>
internal static class NeutralOperatorDatabase
{
    private static readonly DatabaseTemplate Template = new("no-host", async connectionString =>
    {
        await using (var serviceOrders = ServiceOrderContext(connectionString))
            await serviceOrders.Database.MigrateAsync();
        await using (var vertical = VerticalContext(connectionString))
            await vertical.Database.MigrateAsync();
    }, [typeof(ServiceOrderDbContext).Assembly, typeof(NeutralOperatorDbContext).Assembly, Assembly.Load(NeutralOperatorServerPersistence.MigrationsAssembly)]);

    /// <summary>A new, fully migrated database, dropped with <paramref name="databases"/>; returns its connection string.</summary>
    public static async Task<string> CreateMigratedAsync(TrackedDatabases databases)
    {
        var database = await databases.CreateAsync("no", Template);
        return database.UnpooledConnectionString;
    }

    /// <summary>
    /// The connection string of a database that does not exist yet — the migrator creates it, as it would on a brand-new
    /// environment — dropped with <paramref name="databases"/> if it was created.
    /// </summary>
    public static async Task<string> NewNameOnEmptyServerAsync(TrackedDatabases databases)
    {
        var name = PostgisServer.NewDatabaseName("no_empty");
        databases.TrackName(name);
        return (await SharedPostgis.GetServerAsync()).ConnectionStringFor(name, pooling: false);
    }

    /// <summary>The host's own <c>ServiceOrderDbContext</c>, built the way the host builds it, over <paramref name="connectionString"/>.</summary>
    public static ServiceOrderDbContext ServiceOrderContext(string connectionString) =>
        new(new DbContextOptionsBuilder<ServiceOrderDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(NeutralOperatorServerPersistence.MigrationsAssembly))
            .Options);

    /// <summary>The same <c>ServiceOrderDbContext</c> with the migration chain of the <c>GeoAssets.FieldService.Server</c> host — the other isolated vertical database, the reference the isolation SQL of this host's chain claims to reproduce.</summary>
    public static ServiceOrderDbContext FieldServiceChainContext(string connectionString) =>
        new(new DbContextOptionsBuilder<ServiceOrderDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly("GeoAssets.FieldService.Server"))
            .Options);

    /// <summary>The vertical's <c>NeutralOperatorDbContext</c> over <paramref name="connectionString"/>, with its migrations assembly and history table.</summary>
    public static NeutralOperatorDbContext VerticalContext(string connectionString) =>
        new(new DbContextOptionsBuilder<NeutralOperatorDbContext>()
            .UseNpgsql(connectionString, NeutralOperatorDbContext.ConfigureMigrations)
            .Options);

    public static string WithDatabase(string connectionString, string database) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Database = database, Pooling = false }.ConnectionString;
}
