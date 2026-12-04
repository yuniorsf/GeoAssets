using GeoAssets.Core.Interfaces;
using GeoAssets.FieldService.Persistence;
using GeoAssets.NeutralOperator.Persistence;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Persistence;
using GeoAssets.Workflow.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

[assembly: TestFramework(ProcessDatabasesTestFramework.TypeName, ProcessDatabasesTestFramework.AssemblyName)]

namespace GeoAssets.Workflow.EFCore.Tests;

/// <summary>
/// The databases of the service-order-target suites (XD01-306): one per test class, so classes xUnit runs in parallel never
/// see each other's rows, each a copy (XD01-525) of <see cref="Schema"/> on the shared PostGIS server
/// (<see cref="SharedPostgis"/>) — the same CA1515 reason as <see cref="ServiceOrdersRowLevelSecurityPolicyTests"/> keeps this
/// a static rather than an <c>ICollectionFixture</c>. Being a static of the whole process, every one is dropped when the test
/// process exits (<see cref="ProcessDatabases"/>, XD01-564).
///
/// The kernel schema comes from <c>EnsureCreatedAsync</c> (this project has no reference to the hosts
/// that carry the kernel migrations), i.e. straight from the EF model — including the PostgreSQL-only
/// <c>"C"</c> collation on the sortable target columns, which is part of the model. The
/// migrations themselves, and the row-level-security policy, are exercised by
/// GeoAssets.Security.Tests and GeoAssets.FieldService.Server.Tests.
/// </summary>
internal static class PostgresTargetStoreDatabase
{
    /// <summary>The kernel schema from the model, then the NeutralOperator and FieldService chains over it.</summary>
    public static readonly DatabaseTemplate Schema = new("workflow-target-store", async connectionString =>
    {
        await using var db = NewContext(connectionString);
        await db.Database.EnsureCreatedAsync();

        // The NeutralOperator vertical's tables (XD01-380) come from its own migration chain, on the kernel schema.
        await using var neutralOperator = NeutralOperatorTestContext.Over(db);
        await neutralOperator.Database.MigrateAsync();

        // So do the FieldService vertical's (XD01-381): its own chain, on the kernel schema, adding the foreign keys to
        // the kernel's orders that its model does not map.
        await using var fieldService = FieldServiceTestContext.Over(db);
        await fieldService.Database.MigrateAsync();
    }, typeof(ServiceOrderDbContext), typeof(NeutralOperatorDbContext), typeof(FieldServiceDbContext));

    private static readonly SemaphoreSlim StartLock = new(1, 1);
    private static readonly Dictionary<string, (string ConnectionString, DatabaseReset Reset)> Databases = new(StringComparer.Ordinal);

    /// <summary>Returns the connection string of the class database <paramref name="databaseName"/>, creating it on first use.</summary>
    public static async Task<string> EnsureCreatedAsync(string databaseName)
    {
        await StartLock.WaitAsync();
        try
        {
            if (Databases.TryGetValue(databaseName, out var existing)) return existing.ConnectionString;

            var database = await ProcessDatabases.CreateAsync(databaseName, Schema);
            Databases[databaseName] = (database.ConnectionString, await DatabaseReset.CreateAsync(database.ConnectionString));
            return database.ConnectionString;
        }
        finally
        {
            StartLock.Release();
        }
    }

    /// <summary>A context on its own pooled connection, so two of them are two real database sessions.</summary>
    public static ServiceOrderDbContext NewContext(string connectionString, ITenantContext? tenantContext = null) =>
        new PostgresTestDbContext(
            new DbContextOptionsBuilder<ServiceOrderDbContext>().UseNpgsql(connectionString).Options,
            tenantContext);

    /// <summary>Empties what the class's earlier tests wrote to its database (Respawn, XD01-525) — every order and target included.</summary>
    public static async Task ClearAsync(string connectionString)
    {
        DatabaseReset reset;
        await StartLock.WaitAsync();
        try
        {
            reset = Databases.Values.Single(d => string.Equals(d.ConnectionString, connectionString, StringComparison.Ordinal)).Reset;
        }
        finally
        {
            StartLock.Release();
        }

        await reset.ResetAsync();
    }

    /// <summary>
    /// In the migrated schema a trigger fills <c>"ServiceOrders"."RowVersion"</c>; a schema built
    /// by <c>EnsureCreated</c> has no trigger, so inserting an order through
    /// <see cref="EFServiceOrderRepository"/> needs a column default instead — the PostgreSQL
    /// counterpart of <see cref="SqliteTestDbContext"/>. Nothing about targets is altered.
    /// </summary>
    private sealed class PostgresTestDbContext(DbContextOptions<ServiceOrderDbContext> options, ITenantContext? tenantContext)
        : ServiceOrderDbContext(options, tenantContext)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<ServiceOrderRecord>()
                .Property(o => o.RowVersion)
                .HasDefaultValueSql("'\\x01'::bytea");
        }
    }
}
