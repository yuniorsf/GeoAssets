using System.Reflection;
using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.NeutralOperator.Persistence;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace GeoAssets.Tools.NeutralOperatorDataMove.Tests.Support;

/// <summary>
/// The test project's databases on the shared PostGIS server (XD01-525, <see cref="SharedPostgis"/>; never connects anywhere
/// else), from two templates — the kernel's (the kernel's <c>ServiceOrderDbContext</c> chain from <c>GeoAssets.Server</c> up to
/// <see cref="RequiredMigrations.KernelServiceOrders"/>, then
/// the vertical's <c>NeutralOperatorDbContext</c> chain) and NeutralOperator.Server's (its own <c>ServiceOrderDbContext</c>
/// chain, then the vertical's) — handing each test a copy of both as one <see cref="PostgisDatabaseSet"/>
/// (<see cref="CreatePairAsync"/>), so a test starts on migrated databases of its own in
/// milliseconds — dropped with the <see cref="TrackedDatabases"/> of the test or class that made them (XD01-564).
/// </summary>
internal static class MoveDatabases
{
    public const string KernelMigrationsAssembly = "GeoAssets.Server";
    private const string TargetMigrationsAssembly = "GeoAssets.NeutralOperator.Server";

    private static readonly DatabaseTemplate KernelTemplate = new("datamove-kernel", async kernel =>
    {
        // The kernel's identity chain first: some of the ServiceOrderDbContext chain's migrations alter its tables (OrganizationGrants).
        var identity = new GeoIdentityDbContext(
            new DbContextOptionsBuilder<GeoIdentityDbContext>().UseNpgsql(kernel, npgsql => npgsql.MigrationsAssembly(KernelMigrationsAssembly)).Options);
        await using (identity.ConfigureAwait(false))
            await identity.Database.MigrateAsync().ConfigureAwait(false);
        // The kernel chain up to the migration the tool runs against — its head would drop the very tables the tool moves (XD01-404).
        var ctx = ServiceOrderContext(kernel, KernelMigrationsAssembly);
        await using (ctx.ConfigureAwait(false))
            await ctx.GetService<IMigrator>().MigrateAsync(RequiredMigrations.KernelServiceOrders).ConfigureAwait(false);
        var kernelVertical = VerticalContext(kernel);
        await using (kernelVertical.ConfigureAwait(false))
            await kernelVertical.Database.MigrateAsync().ConfigureAwait(false);
    }, [typeof(GeoIdentityDbContext).Assembly, typeof(ServiceOrderDbContext).Assembly, typeof(NeutralOperatorDbContext).Assembly, Assembly.Load(KernelMigrationsAssembly)]);

    private static readonly DatabaseTemplate TargetTemplate = new("datamove-target", async target =>
    {
        var host = ServiceOrderContext(target, TargetMigrationsAssembly);
        await using (host.ConfigureAwait(false))
            await host.Database.MigrateAsync().ConfigureAwait(false);
        var targetVertical = VerticalContext(target);
        await using (targetVertical.ConfigureAwait(false))
            await targetVertical.Database.MigrateAsync().ConfigureAwait(false);
    }, [typeof(ServiceOrderDbContext).Assembly, typeof(NeutralOperatorDbContext).Assembly, Assembly.Load(TargetMigrationsAssembly)]);

    /// <summary>The superuser's connection string to the server's maintenance database.</summary>
    public static async Task<string> AdminAsync() => (await SharedPostgis.GetServerAsync().ConfigureAwait(false)).AdminConnectionString;

    /// <summary>
    /// A kernel database (<see cref="GeoAssetsDatabases.Kernel"/>) and a NeutralOperator.Server one
    /// (<see cref="GeoAssetsDatabases.NeutralOperator"/>), created together and dropped with <paramref name="databases"/>;
    /// returns their connection strings.
    /// </summary>
    public static async Task<(string Kernel, string Target)> CreatePairAsync(TrackedDatabases databases)
    {
        var set = await databases.CreateSetAsync(
        [
            new DatabaseRequest(GeoAssetsDatabases.Kernel, KernelTemplate),
            new DatabaseRequest(GeoAssetsDatabases.NeutralOperator, TargetTemplate),
        ]).ConfigureAwait(false);
        return (set[GeoAssetsDatabases.Kernel].UnpooledConnectionString, set[GeoAssetsDatabases.NeutralOperator].UnpooledConnectionString);
    }

    public static string WithDatabase(string connectionString, string database) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Database = database, Pooling = false }.ConnectionString;

    public static string WithRole(string connectionString, string username, string password) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Username = username, Password = password, Pooling = false }.ConnectionString;

    public static ServiceOrderDbContext ServiceOrderContext(string connectionString, string migrationsAssembly) =>
        new(new DbContextOptionsBuilder<ServiceOrderDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(migrationsAssembly))
            .Options);

    public static NeutralOperatorDbContext VerticalContext(string connectionString) =>
        new(new DbContextOptionsBuilder<NeutralOperatorDbContext>()
            .UseNpgsql(connectionString, NeutralOperatorDbContext.ConfigureMigrations)
            .Options);
}
