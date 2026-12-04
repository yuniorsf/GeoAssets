using System.Reflection;
using GeoAssets.NeutralOperator.Persistence;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.NeutralOperator.Server.Tests.Support;

/// <summary>
/// The suite's databases on the shared PostGIS server (XD01-525, <see cref="SharedPostgis"/>; never connecting anywhere
/// else): a template carrying both migration chains the NeutralOperator host owns — the host's <c>ServiceOrderDbContext</c>
/// chain (assembly <c>GeoAssets.NeutralOperator.Server</c>), then <c>NeutralOperatorDbContext</c>'s — and a copy of it for
/// each test. The same shape as <c>GeoAssets.NeutralOperator.Server.Tests</c>' support type of this name (its internals are
/// not visible to this assembly), under its namespace so the support types linked from there find it.
/// </summary>
internal static class NeutralOperatorDatabase
{
    private const string MigrationsAssembly = "GeoAssets.NeutralOperator.Server";

    private static readonly DatabaseTemplate Template = new("gateway-no-host", async connectionString =>
    {
        await using (var serviceOrders = ServiceOrderContext(connectionString))
            await serviceOrders.Database.MigrateAsync();
        await using (var vertical = VerticalContext(connectionString))
            await vertical.Database.MigrateAsync();
    }, [typeof(ServiceOrderDbContext).Assembly, typeof(NeutralOperatorDbContext).Assembly, Assembly.Load(MigrationsAssembly)]);

    /// <summary>A new, fully migrated database, dropped with <paramref name="databases"/>; returns its connection string.</summary>
    public static async Task<string> CreateMigratedAsync(TrackedDatabases databases)
    {
        var database = await databases.CreateAsync("gateway_no", Template);
        return database.UnpooledConnectionString;
    }

    public static ServiceOrderDbContext ServiceOrderContext(string connectionString) =>
        new(new DbContextOptionsBuilder<ServiceOrderDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(MigrationsAssembly))
            .Options);

    public static NeutralOperatorDbContext VerticalContext(string connectionString) =>
        new(new DbContextOptionsBuilder<NeutralOperatorDbContext>()
            .UseNpgsql(connectionString, NeutralOperatorDbContext.ConfigureMigrations)
            .Options);
}
