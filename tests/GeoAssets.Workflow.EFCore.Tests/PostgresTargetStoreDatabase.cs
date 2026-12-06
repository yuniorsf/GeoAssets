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
/// GeoAssets.Security.Tests and GeoAssets.FieldService.Server.Tests. The one thing of the kernel chain the stores call
/// on PostgreSQL that the model lacks — its <c>SECURITY DEFINER</c> functions (XD01-609) — is added from
/// <see cref="KernelChainFunctionsSql"/>.
/// </summary>
internal static class PostgresTargetStoreDatabase
{
    /// <summary>The kernel schema from the model, then the NeutralOperator and FieldService chains over it.</summary>
    public static readonly DatabaseTemplate Schema = new("workflow-target-store", async connectionString =>
    {
        await using var db = NewContext(connectionString);
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync(KernelChainFunctionsSql);

        // The NeutralOperator vertical's tables (XD01-380) come from its own migration chain, on the kernel schema.
        await using var neutralOperator = NeutralOperatorTestContext.Over(db);
        await neutralOperator.Database.MigrateAsync();

        // So do the FieldService vertical's (XD01-381): its own chain, on the kernel schema, adding the foreign keys to
        // the kernel's orders that its model does not map.
        await using var fieldService = FieldServiceTestContext.Over(db);
        await fieldService.Database.MigrateAsync();
    }, typeof(ServiceOrderDbContext), typeof(NeutralOperatorDbContext), typeof(FieldServiceDbContext));

    /// <summary>
    /// The functions of the kernel chain's migration <c>AddTargetLedgerCrossOrganizationChecks</c> (XD01-609), as it
    /// creates them: <see cref="EFTargetLedgerStore"/> and <see cref="EFServiceOrderTargetRepository"/> call them on
    /// PostgreSQL. A copy, since this project has no reference to the host carrying the migration.
    /// </summary>
    private const string KernelChainFunctionsSql =
        """
        CREATE FUNCTION target_ledger_open_usages(feature_ids text[], excluded_vertical_id text, excluded_order_id text)
            RETURNS TABLE (
                feature_id text, vertical_id text, order_id text, order_type_id text, status text, parent_order_id text,
                exclusivity integer, organization_id uuid)
            LANGUAGE sql STABLE SECURITY DEFINER
            SET search_path = public, pg_temp
            AS $$
                SELECT t."FeatureId"::text, t."VerticalId"::text, o."Id"::text, o."OrderTypeId"::text, o."Status"::text,
                       o."ParentOrderId"::text, NULL::integer, t."OrganizationId"
                FROM "ServiceOrderTargets" t
                JOIN "ServiceOrders" o ON o."Id" = t."ServiceOrderId"
                WHERE t."FeatureId" = ANY (feature_ids)
                  AND t."VerticalId" = 'kernel'
                  AND t."ReleasedAt" IS NULL
                  AND (excluded_vertical_id IS DISTINCT FROM 'kernel' OR excluded_order_id IS NULL
                       OR t."ServiceOrderId" <> excluded_order_id)
                UNION ALL
                SELECT t."FeatureId"::text, t."VerticalId"::text, t."ServiceOrderId"::text, t."OrderTypeId"::text, NULL::text,
                       NULL::text, t."Exclusivity", t."OrganizationId"
                FROM "ServiceOrderTargets" t
                WHERE t."FeatureId" = ANY (feature_ids)
                  AND t."VerticalId" <> 'kernel'
                  AND t."ReleasedAt" IS NULL
                  AND NOT (t."VerticalId" IS NOT DISTINCT FROM excluded_vertical_id
                           AND t."ServiceOrderId" IS NOT DISTINCT FROM excluded_order_id)
            $$;

        CREATE FUNCTION target_ledger_order_organization(vertical_id text, order_id text) RETURNS uuid
            LANGUAGE sql STABLE SECURITY DEFINER
            SET search_path = public, pg_temp
            AS $$
                SELECT t."OrganizationId"
                FROM "ServiceOrderTargets" t
                WHERE t."VerticalId" = target_ledger_order_organization.vertical_id
                  AND t."ServiceOrderId" = target_ledger_order_organization.order_id
                LIMIT 1
            $$;

        CREATE FUNCTION service_order_target_ids_taken(ids text[], vertical_ids text[], order_ids text[], feature_ids text[])
            RETURNS SETOF integer
            LANGUAGE sql STABLE SECURITY DEFINER
            SET search_path = public, pg_temp
            AS $$
                SELECT r.ordinal::integer
                FROM unnest(ids, vertical_ids, order_ids, feature_ids) WITH ORDINALITY AS r(id, vertical_id, order_id, feature_id, ordinal)
                WHERE EXISTS (
                    SELECT 1 FROM "ServiceOrderTargets" t
                    WHERE t."Id" = r.id
                      AND NOT (t."VerticalId" = r.vertical_id AND t."ServiceOrderId" = r.order_id AND t."FeatureId" = r.feature_id))
            $$;
        """;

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
