using FluentAssertions;
using GeoAssets.IpBilling.Persistence;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace GeoAssets.IpBilling.EFCore.Tests;

/// <summary>
/// XD01-538: <c>GeoAssets.IpBilling.Server</c>'s own <see cref="ServiceOrderDbContext"/> chain (baseline
/// <c>InitialIpBillingServiceOrderIsolation</c>, with hand-written SQL for the triggers and row-level security), applied to
/// an empty PostgreSQL after <see cref="IpBillingDbContext"/>'s chain — the order <c>deploy/server/README.md</c> documents —
/// creates the service-order tables and their policies next to the IP-billing tables, both chains recorded in the one
/// <c>public."__EFMigrationsHistory"</c>. Each fact migrates a freshly-named database of its own on the shared PostGIS
/// server (XD01-525, <see cref="SharedPostgis"/>) — never a template copy, since the chains are under test — and drops it.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class IpBillingServiceOrderMigrationChainTests
{
    private const string MigrationsAssemblyName = "GeoAssets.IpBilling.Server";

    private static readonly string[] ServiceOrderTables =
    [
        "OrderActionLogs",
        "OrderActionPermissions",
        "OrderCreationPolicies",
        "OrderDispatches",
        "OrderTypeRecipientActions",
        "OrderTypes",
        "OrderTypeStates",
        "OrderTypeTransitions",
        "OrganizationGrantMirror",
        "OrganizationGrantSyncCursor",
        "ScopedRoleAssignmentMirror",
        "ScopedRoleAssignmentSyncCursor",
        "ServiceOrders",
        "ServiceOrderTargets",
        "WorkflowInboxProcessedMessages",
        "WorkflowOutboxMessages",
    ];

    private static readonly string[] TablesWithRowLevelSecurity = ["OrderActionLogs", "OrderDispatches", "ServiceOrders", "ServiceOrderTargets"];

    private static readonly string[] ServiceOrderFunctions =
    [
        "service_order_dispatched_to_current_organization",
        "service_order_dispatched_to_current_organization_with_access",
        "service_order_keeps_organization",
        "service_order_owned_by_or_granted_to_current_organization",
        "service_order_recipient_action_is_granted",
        "service_order_recipient_actions_granted",
        "service_order_recipient_change_is_granted",
        "service_order_target_ids_taken",
        "service_order_target_stays_on_order",
        "service_order_targets_set_kernel_order_id",
        "touch_service_orders_row_version",
    ];

    // SqlQueryRaw<string> maps a scalar result set through a column named "Value".
    private const string UserTablesSql =
        """
        SELECT table_name::text AS "Value"
        FROM information_schema.tables
        WHERE table_schema = 'public' AND table_type = 'BASE TABLE' AND table_name <> '__EFMigrationsHistory'
        """;

    private const string HistorySql = """SELECT "MigrationId"::text AS "Value" FROM "__EFMigrationsHistory" """;

    private const string RowSecuritySql =
        """
        SELECT (c.relname || ':' || c.relrowsecurity::text || ':' || c.relforcerowsecurity::text)::text AS "Value"
        FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = 'public' AND c.relkind = 'r' AND c.relrowsecurity
        """;

    private const string PoliciesSql =
        """
        SELECT (tablename || '|' || policyname || '|' || permissive || '|' || cmd)::text AS "Value"
        FROM pg_policies WHERE schemaname = 'public'
        """;

    private const string FunctionsSql =
        """
        SELECT p.proname::text AS "Value"
        FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname = 'public' AND (p.proname LIKE 'service_order%' OR p.proname = 'touch_service_orders_row_version')
        """;

    private const string TriggersSql =
        """
        SELECT (c.relname || '|' || t.tgname)::text AS "Value"
        FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid
        WHERE NOT t.tgisinternal
        """;

    [Fact]
    public async Task BothChains_InTheDocumentedOrder_OnAnEmptyDatabase_ApplyEveryMigration_AndCreateTheServiceOrderTables()
    {
        await using var database = await ChainDatabase.CreateAsync();
        await using var ipBilling = database.IpBillingContext();
        await using var serviceOrders = database.ServiceOrderContext();

        await ipBilling.Database.MigrateAsync();
        var ipBillingTables = await QueryAsync(ipBilling, UserTablesSql);
        (await serviceOrders.Database.GetPendingMigrationsAsync()).Should().SatisfyRespectively(
            first => first.Should().EndWith("_InitialIpBillingServiceOrderIsolation"),
            second => second.Should().EndWith("_AddServiceOrderTargetIdCheck"));

        await serviceOrders.Database.MigrateAsync();

        (await ipBilling.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        (await serviceOrders.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        (await QueryAsync(ipBilling, HistorySql)).Should().BeEquivalentTo(
            ipBilling.Database.GetMigrations().Concat(serviceOrders.Database.GetMigrations()),
            "both chains share the default history table (so either context's GetAppliedMigrations lists both), each recording its own migration ids");
        ipBillingTables.Should().NotIntersectWith(ServiceOrderTables);
        (await QueryAsync(ipBilling, UserTablesSql)).Should().BeEquivalentTo(ipBillingTables.Concat(ServiceOrderTables));
    }

    [Fact]
    public async Task ServiceOrderChain_EnablesNotForcesRowLevelSecurity_WithTheIsolatedHostsPolicies_TriggersAndFunctions()
    {
        await using var database = await ChainDatabase.CreateMigratedAsync();
        await using var db = database.ServiceOrderContext();

        (await QueryAsync(db, RowSecuritySql)).Should().BeEquivalentTo(TablesWithRowLevelSecurity.Select(t => $"{t}:true:false"));
        (await QueryAsync(db, PoliciesSql)).Should().BeEquivalentTo(
            "OrderActionLogs|dispatch_recipient_insert_policy|PERMISSIVE|INSERT",
            "OrderActionLogs|dispatch_recipient_select_policy|PERMISSIVE|SELECT",
            "OrderActionLogs|tenant_isolation_policy|PERMISSIVE|ALL",
            "OrderDispatches|dispatch_recipient_select_policy|PERMISSIVE|SELECT",
            "OrderDispatches|tenant_isolation_policy|PERMISSIVE|ALL",
            "ServiceOrders|dispatch_recipient_action_update_policy|PERMISSIVE|UPDATE",
            "ServiceOrders|dispatch_recipient_select_policy|PERMISSIVE|SELECT",
            "ServiceOrders|dispatch_recipient_update_policy|PERMISSIVE|UPDATE",
            "ServiceOrders|organization_is_fixed_policy|RESTRICTIVE|UPDATE",
            "ServiceOrders|tenant_isolation_policy|PERMISSIVE|ALL",
            "ServiceOrderTargets|dispatch_recipient_select_policy|PERMISSIVE|SELECT",
            "ServiceOrderTargets|dispatch_recipient_update_policy|PERMISSIVE|UPDATE",
            "ServiceOrderTargets|ledger_vertical_isolation_policy|RESTRICTIVE|ALL",
            "ServiceOrderTargets|ledger_vertical_tenant_policy|PERMISSIVE|ALL",
            "ServiceOrderTargets|tenant_isolation_policy|PERMISSIVE|ALL");
        (await QueryAsync(db, TriggersSql)).Should().BeEquivalentTo(
            "ServiceOrders|service_orders_row_version_touch",
            "ServiceOrderTargets|service_order_targets_kernel_order_id");
        (await QueryAsync(db, FunctionsSql)).Should().BeEquivalentTo(ServiceOrderFunctions);
        (await QueryAsync(db, """SELECT count(*)::text AS "Value" FROM "OrderTypeRecipientActions" """))
            .Should().ContainSingle().Which.Should().Be("0", "no order type of this host is seeded by the chain");
    }

    [Fact]
    public async Task NeitherModel_HasChangesItsChainDoesNotAlreadyContain()
    {
        await using var database = await ChainDatabase.CreateMigratedAsync();
        await using var ipBilling = database.IpBillingContext();
        await using var serviceOrders = database.ServiceOrderContext();

        serviceOrders.Database.HasPendingModelChanges().Should().BeFalse("a model change without a migration would leave this host's database behind the code");
        ipBilling.Database.HasPendingModelChanges().Should().BeFalse("a model change without a migration would leave this host's database behind the code");
    }

    [Fact]
    public async Task ServiceOrderChain_MigratedDownToZero_RemovesOnlyItsOwnObjects_AndReappliesCleanly()
    {
        await using var database = await ChainDatabase.CreateMigratedAsync();
        await using var ipBilling = database.IpBillingContext();
        await using var serviceOrders = database.ServiceOrderContext();
        var allTables = await QueryAsync(ipBilling, UserTablesSql);

        await serviceOrders.GetService<IMigrator>().MigrateAsync(Migration.InitialDatabase);

        (await QueryAsync(ipBilling, HistorySql)).Should().BeEquivalentTo(
            ipBilling.Database.GetMigrations(), "the service-order chain's Down removes only its own history rows");
        (await QueryAsync(ipBilling, UserTablesSql)).Should().BeEquivalentTo(allTables.Except(ServiceOrderTables, StringComparer.Ordinal));
        (await QueryAsync(ipBilling, PoliciesSql)).Should().BeEmpty();
        (await QueryAsync(ipBilling, FunctionsSql)).Should().BeEmpty();

        await serviceOrders.Database.MigrateAsync();

        (await serviceOrders.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        (await QueryAsync(ipBilling, UserTablesSql)).Should().BeEquivalentTo(allTables);
    }

    private static Task<List<string>> QueryAsync(DbContext db, string sql) => db.Database.SqlQueryRaw<string>(sql).ToListAsync();

    /// <summary>A freshly-named database of this process on the shared server; disposing it drops it.</summary>
    private sealed class ChainDatabase : IAsyncDisposable
    {
        private readonly PostgisServer _server;
        private readonly string _name;
        private readonly string _connectionString;

        private ChainDatabase(PostgisServer server, string name)
        {
            _server = server;
            _name = name;
            _connectionString = server.ConnectionStringFor(name, pooling: false);
        }

        /// <summary>A database that does not exist yet — the first <c>MigrateAsync</c> creates it, as on a brand-new environment.</summary>
        public static async Task<ChainDatabase> CreateAsync() =>
            new(await SharedPostgis.GetServerAsync(), PostgisServer.NewDatabaseName("ipbilling_so_chain"));

        /// <summary>A new database with both chains applied in the documented order: <see cref="IpBillingDbContext"/>, then <see cref="ServiceOrderDbContext"/>.</summary>
        public static async Task<ChainDatabase> CreateMigratedAsync()
        {
            var database = await CreateAsync();
            await using (var ipBilling = database.IpBillingContext())
                await ipBilling.Database.MigrateAsync();
            await using (var serviceOrders = database.ServiceOrderContext())
                await serviceOrders.Database.MigrateAsync();
            return database;
        }

        /// <summary><see cref="IpBillingDbContext"/> as the host builds it: migrations from its assembly, default history table.</summary>
        public IpBillingDbContext IpBillingContext() =>
            new(new DbContextOptionsBuilder<IpBillingDbContext>()
                .UseNpgsql(_connectionString, npgsql => npgsql.MigrationsAssembly(MigrationsAssemblyName))
                .Options);

        /// <summary>The workflow's <see cref="ServiceOrderDbContext"/> as the host builds it: migrations from its assembly, default history table.</summary>
        public ServiceOrderDbContext ServiceOrderContext() =>
            new(new DbContextOptionsBuilder<ServiceOrderDbContext>()
                .UseNpgsql(_connectionString, npgsql => npgsql.MigrationsAssembly(MigrationsAssemblyName))
                .Options);

        public async ValueTask DisposeAsync() => await _server.DropDatabaseAsync(_name);
    }
}
