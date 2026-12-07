using FluentAssertions;
using GeoAssets.NeutralOperator.Modules;
using GeoAssets.NeutralOperator.Persistence;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using GeoAssets.Workflow.Persistence.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace GeoAssets.Security.Tests;

/// <summary>
/// XD01-404 against the <c>GeoAssets.Server</c> history: the kernel's <c>DropNeutralOperatorTablesFromKernel</c> drops what the
/// NeutralOperator vertical left in the kernel's database — the three occupancy tables in <c>public</c> (a kernel chain the
/// NeutralOperator chain never ran on) or in <c>neutral_operator</c> (after its baseline adopted them), with the saga tables, that
/// chain's history and the schema when nothing else is in it — and refuses, dropping nothing, while a NeutralOperator order is
/// left in <c>"ServiceOrders"</c> or any of the tables holds a row.
/// </summary>
public partial class ServiceOrderMigrationChainTests
{
    private const string DropNeutralOperatorMigrationName = "DropNeutralOperatorTablesFromKernel";
    private const string NeutralOperatorSchema = "neutral_operator";
    private const string NeutralOperatorHistory = "__EFMigrationsHistory_neutral_operator";
    private const string PoleTable = "field_pole_occupancies";
    private const string EntryTable = "field_pole_occupancy_entries";
    private const string ChangeSetTable = "ServiceOrderOccupancyChangeSets";
    private const string SagaTable = "occupancy_apply_sagas";
    private const string SagaPoleTable = "occupancy_apply_saga_poles";

    private static readonly string[] OccupancyTables = [ChangeSetTable, EntryTable, PoleTable];
    private static readonly string[] AdoptedTables = [ChangeSetTable, EntryTable, PoleTable, SagaPoleTable, SagaTable];
    private static readonly Guid DropOrg = new("e0e0e0e0-0000-4000-8000-000000000404");

    public static TheoryData<string> KernelOccupancyTableNames => [.. OccupancyTables];

    public static TheoryData<string> AdoptedTableNames => [.. AdoptedTables];

    /// <summary>Every order type the NeutralOperator module registers — what the migration's first guard must recognize.</summary>
    public static TheoryData<string> NeutralOperatorOrderTypeIds
    {
        get
        {
            var registry = new OrderTypeRegistry();
            NeutralOperatorModule.RegisterOrderTypes(registry);
            return [.. registry.All.Select(type => type.Id)];
        }
    }

    [Fact]
    public async Task DropNeutralOperatorTables_OnTheKernelChainAlone_DropsTheThreeEmptyPublicTablesWithTheirPolicies_DownChangesNothing()
    {
        await using var db = await NewContextOnEmptyDatabaseAsync();
        var (drop, previous) = DropNeutralOperatorAndPreviousMigrations(db);
        drop.Should().Be(db.Database.GetMigrations().Last(), "the drop is the kernel chain's head");
        await db.GetService<IMigrator>().MigrateAsync(previous);
        foreach (var table in OccupancyTables)
            (await TableExistsAsync(db, "public", table)).Should().BeTrue($"{table} exists before the drop");
        (await QueryAsync(db, OccupancyPoliciesInSql("public"))).Should().HaveCount(3);

        await db.GetService<IMigrator>().MigrateAsync(drop);

        (await db.Database.GetAppliedMigrationsAsync()).Should().Contain(drop);
        foreach (var table in OccupancyTables)
            (await TableExistsAsync(db, "public", table)).Should().BeFalse($"{table} was dropped");
        (await QueryAsync(db, OccupancyPoliciesInSql("public"))).Should().BeEmpty("the policies went with their tables");
        (await QueryAsync(db, """SELECT (to_regclass('public."ServiceOrderTargets"') IS NOT NULL)::text AS "Value" """)).Should().Equal("true");
        (await SchemaExistsAsync(db)).Should().BeFalse();

        await db.GetService<IMigrator>().MigrateAsync(previous);

        (await db.Database.GetAppliedMigrationsAsync()).Should().NotContain(drop);
        foreach (var table in OccupancyTables)
            (await TableExistsAsync(db, "public", table)).Should().BeFalse("Down recreates nothing: the tables are NeutralOperator.Server's");
    }

    [Fact]
    public async Task DropNeutralOperatorTables_AfterTheNeutralOperatorChainAdoptedThem_DropsEveryTableItsHistoryAndTheSchema()
    {
        await using var db = await NewContextOnEmptyDatabaseAsync();
        var (drop, previous) = DropNeutralOperatorAndPreviousMigrations(db);
        await db.GetService<IMigrator>().MigrateAsync(previous);
        await using (var neutralOperator = NewNeutralOperatorContext(db))
            await neutralOperator.Database.MigrateAsync();
        foreach (var table in AdoptedTables)
            (await TableExistsAsync(db, NeutralOperatorSchema, table)).Should().BeTrue($"{table} is in {NeutralOperatorSchema} before the drop");
        (await TableExistsAsync(db, NeutralOperatorSchema, NeutralOperatorHistory)).Should().BeTrue();

        await db.GetService<IMigrator>().MigrateAsync(drop);

        (await SchemaExistsAsync(db)).Should().BeFalse("the schema held nothing but what the migration dropped");
        foreach (var table in OccupancyTables)
            (await TableExistsAsync(db, "public", table)).Should().BeFalse();
        (await QueryAsync(db, OccupancyPoliciesInSql(NeutralOperatorSchema))).Should().BeEmpty();
        (await QueryAsync(db, """SELECT count(*)::text AS "Value" FROM "ServiceOrderTargets" """)).Should().Equal("0");
    }

    [Fact]
    public async Task DropNeutralOperatorTables_LeavesASchemaThatHoldsSomethingElse_InPlace()
    {
        await using var db = await NewContextOnEmptyDatabaseAsync();
        var (drop, previous) = DropNeutralOperatorAndPreviousMigrations(db);
        await db.GetService<IMigrator>().MigrateAsync(previous);
        await using (var neutralOperator = NewNeutralOperatorContext(db))
            await neutralOperator.Database.MigrateAsync();
        await ExecAsync(db, "CREATE TABLE neutral_operator.operator_notes (id integer PRIMARY KEY)");
        await ExecAsync(db, "INSERT INTO neutral_operator.operator_notes VALUES (1)");

        await db.GetService<IMigrator>().MigrateAsync(drop);

        (await SchemaExistsAsync(db)).Should().BeTrue("a schema that still holds another object is never dropped");
        (await QueryAsync(db, """SELECT count(*)::text AS "Value" FROM neutral_operator.operator_notes""")).Should().Equal("1");
        foreach (var table in AdoptedTables.Append(NeutralOperatorHistory))
            (await TableExistsAsync(db, NeutralOperatorSchema, table)).Should().BeFalse($"{table} was dropped all the same");
    }

    [Fact]
    public async Task DropNeutralOperatorTables_WhereNoneOfItExists_IsANoOp()
    {
        await using var db = await NewContextOnEmptyDatabaseAsync();
        var (drop, previous) = DropNeutralOperatorAndPreviousMigrations(db);
        await db.GetService<IMigrator>().MigrateAsync(previous);
        foreach (var table in OccupancyTables)
            await ExecAsync(db, $"""DROP TABLE public."{table}" """);
        var relations = await KernelRelationsAsync(db);

        await db.GetService<IMigrator>().MigrateAsync(drop);
        await ExecAsync(db, $"""DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" = '{drop}'""");
        await db.GetService<IMigrator>().MigrateAsync(drop);

        (await db.Database.GetAppliedMigrationsAsync()).Should().Contain(drop);
        (await KernelRelationsAsync(db)).Should().Equal(relations, "nothing was there to drop, twice");
    }

    [Theory]
    [MemberData(nameof(KernelOccupancyTableNames))]
    public async Task DropNeutralOperatorTables_WhenAPublicTableHoldsRows_RaisesNamingItAndItsRowCount_AndDropsNothing(string table)
    {
        await using var db = await NewContextOnEmptyDatabaseAsync();
        var (drop, previous) = DropNeutralOperatorAndPreviousMigrations(db);
        await db.GetService<IMigrator>().MigrateAsync(previous);
        await InsertNeutralOperatorRowsAsync(db, "public", table, 2);

        var up = () => db.GetService<IMigrator>().MigrateAsync(drop);

        (await up.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Be(
            $"Cannot drop public.{table} from the kernel database: it holds 2 row(s). Move them to NeutralOperator.Server's database first.");
        (await db.Database.GetAppliedMigrationsAsync()).Should().NotContain(drop, "the history did not advance");
        foreach (var kept in OccupancyTables)
            (await TableExistsAsync(db, "public", kept)).Should().BeTrue($"{kept} survived the refused drop");
        (await QueryAsync(db, $"""SELECT count(*)::text AS "Value" FROM public."{table}" """)).Should().Equal("2");
    }

    [Theory]
    [MemberData(nameof(AdoptedTableNames))]
    public async Task DropNeutralOperatorTables_WhenAnAdoptedTableHoldsRows_RaisesNamingItAndItsRowCount_AndDropsNothing(string table)
    {
        await using var db = await NewContextOnEmptyDatabaseAsync();
        var (drop, previous) = DropNeutralOperatorAndPreviousMigrations(db);
        await db.GetService<IMigrator>().MigrateAsync(previous);
        await using (var neutralOperator = NewNeutralOperatorContext(db))
            await neutralOperator.Database.MigrateAsync();
        await InsertNeutralOperatorRowsAsync(db, NeutralOperatorSchema, table, 3);

        var up = () => db.GetService<IMigrator>().MigrateAsync(drop);

        (await up.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Be(
            $"Cannot drop {NeutralOperatorSchema}.{table} from the kernel database: it holds 3 row(s). Move them to NeutralOperator.Server's database first.");
        (await db.Database.GetAppliedMigrationsAsync()).Should().NotContain(drop);
        foreach (var kept in AdoptedTables.Append(NeutralOperatorHistory))
            (await TableExistsAsync(db, NeutralOperatorSchema, kept)).Should().BeTrue($"{kept} survived the refused drop");
        (await QueryAsync(db, $"""SELECT count(*)::text AS "Value" FROM neutral_operator."{table}" """)).Should().Equal("3");
    }

    [Theory]
    [MemberData(nameof(NeutralOperatorOrderTypeIds))]
    public async Task DropNeutralOperatorTables_WhileANeutralOperatorOrderIsLeft_RaisesNamingTheDataMoveTool_AndDropsNothing(string orderTypeId)
    {
        ArgumentNullException.ThrowIfNull(orderTypeId);
        await using var db = await NewContextOnEmptyDatabaseAsync();
        var (drop, previous) = DropNeutralOperatorAndPreviousMigrations(db);
        await db.GetService<IMigrator>().MigrateAsync(previous);
        await InsertOrderAsync(db, "no-1", orderTypeId);
        await InsertOrderAsync(db, "no-2", orderTypeId.ToUpperInvariant());
        await InsertOrderAsync(db, "kernel-1", "inspection");

        var up = () => db.GetService<IMigrator>().MigrateAsync(drop);

        (await up.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Be(
            "Cannot drop the NeutralOperator tables from the kernel database: it holds 2 NeutralOperator order(s). Move them to NeutralOperator.Server's database first with tools/GeoAssets.Tools.NeutralOperatorDataMove (XD01-391, runbook in deploy/neutral-operator/README.md).",
            "the order types compare ignoring case, like the registry and the data move tool; the kernel's own order does not count");
        (await db.Database.GetAppliedMigrationsAsync()).Should().NotContain(drop);
        foreach (var table in OccupancyTables)
            (await TableExistsAsync(db, "public", table)).Should().BeTrue($"{table} survived the refused drop");
    }

    [Fact]
    public async Task DropNeutralOperatorTables_WithOnlyOtherVerticalsOrders_Applies()
    {
        await using var db = await NewContextOnEmptyDatabaseAsync();
        var (drop, previous) = DropNeutralOperatorAndPreviousMigrations(db);
        await db.GetService<IMigrator>().MigrateAsync(previous);
        await InsertOrderAsync(db, "kernel-1", "inspection");
        await InsertOrderAsync(db, "field-1", "pole-census-inspection");
        await InsertOrderAsync(db, "field-2", "isp-cut-and-remove-os");

        await db.GetService<IMigrator>().MigrateAsync(drop);

        (await db.Database.GetAppliedMigrationsAsync()).Should().Contain(drop);
        (await QueryAsync(db, """SELECT count(*)::text AS "Value" FROM "ServiceOrders" """)).Should().Equal("3");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Migrates the kernel chain to the migration before <c>DropNeutralOperatorTablesFromKernel</c>: the last one under which the
    /// occupancy tables are still in <c>public</c> — for the facts that write rows into them.
    /// </summary>
    private static Task MigrateToTheLastMigrationHoldingTheNeutralOperatorTablesAsync(ServiceOrderDbContext db) =>
        db.GetService<IMigrator>().MigrateAsync(DropNeutralOperatorAndPreviousMigrations(db).Previous);

    private static (string Drop, string Previous) DropNeutralOperatorAndPreviousMigrations(ServiceOrderDbContext db)
    {
        var chain = db.Database.GetMigrations().ToList();
        var drop = chain.Single(id => id.EndsWith("_" + DropNeutralOperatorMigrationName, StringComparison.Ordinal));
        return (drop, chain[chain.IndexOf(drop) - 1]);
    }

    private static NeutralOperatorDbContext NewNeutralOperatorContext(ServiceOrderDbContext db) =>
        new(new DbContextOptionsBuilder<NeutralOperatorDbContext>()
            .UseNpgsql(db.Database.GetConnectionString(), NeutralOperatorDbContext.ConfigureMigrations)
            .Options);

    private static string OccupancyPoliciesInSql(string schema) =>
        $"""
        SELECT (tablename || ':' || policyname)::text AS "Value" FROM pg_policies
        WHERE schemaname = '{schema}' AND tablename IN ('{PoleTable}', '{EntryTable}', '{ChangeSetTable}', '{SagaPoleTable}')
        ORDER BY tablename COLLATE "C"
        """;

    private static async Task<bool> TableExistsAsync(ServiceOrderDbContext db, string schema, string table) =>
        string.Equals((await QueryAsync(db, $"""SELECT (to_regclass('{schema}."{table}"') IS NOT NULL)::text AS "Value" """)).Single(), "true", StringComparison.Ordinal);

    private static async Task<bool> SchemaExistsAsync(ServiceOrderDbContext db) =>
        string.Equals((await QueryAsync(db, $"""SELECT (to_regnamespace('{NeutralOperatorSchema}') IS NOT NULL)::text AS "Value" """)).Single(), "true", StringComparison.Ordinal);

    private static Task<List<string>> KernelRelationsAsync(ServiceOrderDbContext db) =>
        QueryAsync(db, """
            SELECT (n.nspname || '.' || c.relname || ':' || c.relkind::text)::text AS "Value"
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname IN ('public', 'neutral_operator') ORDER BY n.nspname COLLATE "C", c.relname COLLATE "C"
            """);

    /// <summary>Runs one statement as the table owner, as written — no placeholder of EF's in the way of a JSON literal.</summary>
    private static Task ExecAsync(ServiceOrderDbContext db, string sql) => FieldServiceMigrationContract.ExecuteAsync(db, sql);

    private static async Task InsertOrderAsync(ServiceOrderDbContext db, string id, string orderTypeId)
    {
        await using var connection = new NpgsqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO "ServiceOrders" ("Id", "Title", "Description", "OrderTypeId", "Status", "Priority", "CreatedBy", "OrganizationId", "CreatedAt", "AttributesJson", "FeatureIdsJson")
            VALUES (@id, 'Order', '', @type, 'Draft', 0, 'tester', @org, now(), '{}', '[]')
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("type", orderTypeId);
        command.Parameters.AddWithValue("org", DropOrg);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Puts <paramref name="rows"/> rows in <paramref name="schema"/>.<paramref name="table"/>, written as the table owner, with what
    /// a row needs elsewhere: a kernel order and target under a change set, a pole under an entry, a saga under a saga pole. Those
    /// come after <paramref name="table"/> in the order the migration checks, so it names <paramref name="table"/>.
    /// </summary>
    private static async Task InsertNeutralOperatorRowsAsync(ServiceOrderDbContext db, string schema, string table, int rows)
    {
        var pole = Guid.NewGuid();
        var saga = Guid.NewGuid();
        await InsertOrderAsync(db, "drop-no-ord", "inspection");
        await ExecAsync(db, $"""
            INSERT INTO "ServiceOrderTargets" ("Id", "ServiceOrderId", "FeatureId", "AssetTypeId", "ActivityIdsJson", "Status", "ConflictLevel", "AddedAt", "AddedBy", "OrganizationId", "Version")
            VALUES ('drop-no-t1', 'drop-no-ord', 'pole-1', 'pole', '[]', 'Pending', 0, now(), 'tester', '{DropOrg}', 0)
            """);
        if (string.Equals(table, EntryTable, StringComparison.Ordinal))
            await ExecAsync(db, $"""INSERT INTO {schema}.{PoleTable} ("Id", "PoleFeatureId", "OrganizationId", "Version", "UpdatedAt") VALUES ('{pole}', 'pole-1', '{DropOrg}', 1, now())""");
        if (string.Equals(table, SagaPoleTable, StringComparison.Ordinal))
            await ExecAsync(db, SagaSql(schema, saga, 1));

        for (var i = 0; i < rows; i++)
        {
            var id = Guid.NewGuid();
            var sql = table switch
            {
                PoleTable => $"""INSERT INTO {schema}.{PoleTable} ("Id", "PoleFeatureId", "OrganizationId", "Version", "UpdatedAt") VALUES ('{id}', 'pole-{i}', '{DropOrg}', 1, now())""",
                EntryTable => $"""INSERT INTO {schema}.{EntryTable} ("Id", "PoleOccupancyId", "SlotIndex", "Status", "CableDiameterMm", "CableLoadDaN", "OrganizationId") VALUES ('{id}', '{pole}', {i + 1}, 'AuthorizedContracted', 10, 20, '{DropOrg}')""",
                ChangeSetTable => $"""
                    INSERT INTO {schema}."{ChangeSetTable}" ("Id", "ServiceOrderId", "TargetId", "PoleFeatureId", "ChangesJson", "BaselineVersion", "Status", "StagedBy", "StagedAt", "ClosedAt", "OrganizationId")
                    VALUES ('{id}', 'drop-no-ord', 'drop-no-t1', 'pole-1', '[]', 0, 'Discarded', 'tester', now(), now(), '{DropOrg}')
                    """,
                SagaTable => SagaSql(schema, id, i + 1),
                SagaPoleTable => $"""
                    INSERT INTO {schema}.{SagaPoleTable} ("BatchId", "PoleFeatureId", "BaselineVersion", "AppliedVersion", "BaselineEntriesJson", "OrganizationId")
                    VALUES ('{saga}', 'pole-{i}', 1, 2, '[]', '{DropOrg}')
                    """,
                _ => throw new ArgumentOutOfRangeException(nameof(table), table, "Not one of the NeutralOperator tables."),
            };
            await ExecAsync(db, sql);
        }
    }

    private static string SagaSql(string schema, Guid batchId, int attempt) =>
        $"""
        INSERT INTO {schema}.{SagaTable} ("BatchId", "ServiceOrderId", "OrderTypeId", "Attempt", "PreviousStatus", "ApprovedStatus", "RequestedBy",
            "RequestedAt", "LastRequestedAt", "RetryCount", "State", "ConflictingFeatureIdsJson", "BatchJson", "OrganizationId")
        VALUES ('{batchId}', 'drop-no-ord', 'shared-use-pole-work', {attempt}, 'Completed', 'Approved', 'tester', now(), now(), 0, 'Applied', '[]', '[]', '{DropOrg}')
        """;
}
