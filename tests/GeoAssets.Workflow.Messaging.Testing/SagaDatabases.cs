using System.Reflection;
using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.NeutralOperator.Persistence;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>
/// The databases of the live-broker suites on the shared PostGIS server (XD01-525), each a copy of a template built by the
/// production migrations: the kernel's (<see cref="GeoAssetsDbContext"/>, then <see cref="GeoIdentityDbContext"/> and
/// <see cref="ServiceOrderDbContext"/> from <c>GeoAssets.Server</c>) and the NeutralOperator microservice's (its own
/// <see cref="ServiceOrderDbContext"/> chain from <c>GeoAssets.NeutralOperator.Server</c>, then
/// <see cref="NeutralOperatorDbContext"/>'s) — two databases, as the two hosts have in production.
/// </summary>
public static class SagaDatabases
{
    /// <summary>The kernel's migrations assembly of its identity and service-order contexts.</summary>
    public const string KernelMigrationsAssembly = "GeoAssets.Server";

    /// <summary>The NeutralOperator microservice's migrations assembly of its service-order context.</summary>
    public const string NeutralOperatorMigrationsAssembly = "GeoAssets.NeutralOperator.Server";

    /// <summary>The kernel's three chains.</summary>
    public static readonly DatabaseTemplate Kernel = new("broker-kernel", async connectionString =>
    {
        await using (var geoAssets = new GeoAssetsDbContext(GeoAssetsOptions(connectionString)))
            await geoAssets.Database.MigrateAsync();
        await using (var identity = new GeoIdentityDbContext(new DbContextOptionsBuilder<GeoIdentityDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(KernelMigrationsAssembly)).Options))
            await identity.Database.MigrateAsync();
        await using (var serviceOrders = ServiceOrders(connectionString, KernelMigrationsAssembly))
            await serviceOrders.Database.MigrateAsync();
    }, [typeof(GeoAssetsDbContext).Assembly, typeof(GeoIdentityDbContext).Assembly, typeof(ServiceOrderDbContext).Assembly, Assembly.Load(KernelMigrationsAssembly)]);

    /// <summary>The NeutralOperator microservice's two chains.</summary>
    public static readonly DatabaseTemplate NeutralOperator = new("broker-neutral-operator", async connectionString =>
    {
        await using (var serviceOrders = ServiceOrders(connectionString, NeutralOperatorMigrationsAssembly))
            await serviceOrders.Database.MigrateAsync();
        await using (var vertical = new NeutralOperatorDbContext(new DbContextOptionsBuilder<NeutralOperatorDbContext>()
            .UseNpgsql(connectionString, NeutralOperatorDbContext.ConfigureMigrations).Options))
            await vertical.Database.MigrateAsync();
    }, [typeof(ServiceOrderDbContext).Assembly, typeof(NeutralOperatorDbContext).Assembly, Assembly.Load(NeutralOperatorMigrationsAssembly)]);

    /// <summary>A kernel database and a NeutralOperator database of their own (<see cref="GeoAssetsDatabases"/>' logical names); disposing the set drops both.</summary>
    public static async Task<PostgisDatabaseSet> CreateSagaSetAsync() =>
        await (await SharedPostgis.GetServerAsync()).CreateDatabaseSetAsync(
        [
            new DatabaseRequest(GeoAssetsDatabases.Kernel, Kernel),
            new DatabaseRequest(GeoAssetsDatabases.NeutralOperator, NeutralOperator),
        ]);

    /// <summary>A kernel database of its own — the outbox dispatch suites need only its <see cref="ServiceOrderDbContext"/>.</summary>
    public static async Task<PostgisDatabase> CreateKernelAsync() =>
        await (await SharedPostgis.GetServerAsync()).CreateDatabaseAsync("broker_outbox", Kernel);

    public static DbContextOptions<GeoAssetsDbContext> GeoAssetsOptions(string connectionString) =>
        new DbContextOptionsBuilder<GeoAssetsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.UseNetTopologySuite())
            .Options;

    public static ServiceOrderDbContext ServiceOrders(string connectionString, string migrationsAssembly) =>
        new(new DbContextOptionsBuilder<ServiceOrderDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(migrationsAssembly))
            .Options);
}
