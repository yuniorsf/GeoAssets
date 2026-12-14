using System.Globalization;
using FluentAssertions;
using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.FieldService.Persistence;
using GeoAssets.Persistence.Postgres.Interceptors;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Messaging.Protobuf;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using GeoAssets.Workflow.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Xunit;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>
/// XD01-610 — the real <see cref="InspectionCommitService"/> on this host's real chains (its <see cref="ServiceOrderDbContext"/>
/// history, then the FieldService chain), connecting as <see cref="AppRole"/>: <c>LOGIN NOSUPERUSER NOBYPASSRLS</c>, owner of
/// nothing, with the DML grants production gives the hosts' role, so every row-level security policy applies; the contexts carry
/// the tenant interceptors the host registers. Organization A signs off an order of its own whose contractor is organization C:
/// the posting to C is written (it was refused before the chain's <c>AdmitOrderOrganizationPostingsUnderRowLevelSecurity</c>,
/// and the whole commit rolled back), A still reads none of C's postings, C reads all of its own, and a posting of an order of
/// another organization under C's name is still refused.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class NonOwnerRoleInspectionCommitTests : IAsyncLifetime, IAsyncDisposable
{
    /// <summary>The hosts' production role for this suite.</summary>
    public const string AppRole = "xd610_fieldservice_app";

    private const string AppRolePassword = "xd610_fieldservice_app";
    private const string MigrationsAssemblyName = "GeoAssets.FieldService.Server";
    private const string ItemCode = "US-EL-014";
    private const string RowSecurityViolation = "42501";

    private static readonly SemaphoreSlim RoleLock = new(1, 1);
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid OrgA = new("a6100000-0000-4000-8000-00000000000a");
    private static readonly Guid OrgB = new("a6100000-0000-4000-8000-00000000000b");
    private static readonly Guid OrgC = new("a6100000-0000-4000-8000-00000000000c");
    private static readonly Guid ExistingPostingOfC = new("c6100000-0000-4000-8000-00000000000c");

    private readonly TrackedDatabases _databases = new();
    private readonly OrderTypeRegistry _registry = new();
    private readonly FakeTimeProvider _clock = new(Now);

    public NonOwnerRoleInspectionCommitTests() => FieldWorkOrderTypes.RegisterAll(_registry);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _databases.DisposeAsync();

    ValueTask IAsyncDisposable.DisposeAsync() => _databases.DisposeAsync();

    [Fact]
    public async Task TheRole_IsNeitherSuperuserNorOwner_AndDoesNotBypassRowLevelSecurity()
    {
        var (_, app) = await NewDatabaseAsync(atHead: true);
        await using var connection = new NpgsqlConnection(app);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT r.rolsuper, r.rolbypassrls,
                   (SELECT count(*) FROM pg_tables t WHERE t.schemaname IN ('public', 'field_service') AND t.tableowner = current_user)
            FROM pg_roles r WHERE r.rolname = current_user
            """, connection);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();

        reader.GetBoolean(0).Should().BeFalse();
        reader.GetBoolean(1).Should().BeFalse();
        reader.GetInt64(2).Should().Be(0);
    }

    [Fact]
    public async Task AnInspection_OfTheSessionsOwnOrder_PostsToAnotherContractor_WhoAloneReadsIt()
    {
        var (owner, app) = await NewDatabaseAsync(atHead: true);
        var (orderId, rowVersion) = await SeedAsync(owner, app);

        InspectionCommitResult result;
        await using (var kernel = NewKernel(app, OrgA))
        await using (var fieldService = NewFieldService(kernel, OrgA))
            result = await NewService(kernel, fieldService).CommitAsync(orderId, rowVersion, "inspector-1", "catalog-primary");

        var posted = result.Postings.Should().ContainSingle().Subject;
        posted.ContractorOrganizationId.Should().Be(OrgC);
        posted.TotalBrl.Should().Be(2m * 2.5m * 1.2m * 85m);

        // Written, with the order's transition and the outbox message (read as the owner).
        (await QueryAsync(owner, """SELECT ("ServiceOrderId" || ':' || "ContractorOrganizationId")::text FROM field_service.field_contractor_us_postings ORDER BY "PostedAtUtc" """))
            .Should().Equal($"ord-c:{OrgC}", $"{orderId}:{OrgC}");
        (await QueryAsync(owner, $"""SELECT "Status" FROM "ServiceOrders" WHERE "Id" = '{orderId}'""")).Should().Equal(FieldWorkStatus.Inspected);
        (await QueryAsync(owner, $"""SELECT count(*)::text FROM "WorkflowOutboxMessages" WHERE "PartitionKey" = '{orderId}'""")).Should().Equal("1");

        // The order's organization reads none of the contractor's postings — the one it just wrote included ...
        (await PostingIdsAsync(app, OrgA)).Should().BeEmpty();
        await using (var kernel = NewKernel(app, OrgA))
        await using (var fieldService = NewFieldService(kernel, OrgA))
            (await new EFContractorUsPostingRepository(fieldService).GetByServiceOrderIdAsync(orderId)).Should().BeEmpty();

        // ... the contractor reads both of its own.
        (await PostingIdsAsync(app, OrgC)).Should().BeEquivalentTo([ExistingPostingOfC.ToString(), posted.Id.ToString()]);
    }

    [Fact]
    public async Task WithoutTheMigration_TheSameInspection_IsRefusedAndRollsBackWhole()
    {
        var (owner, app) = await NewDatabaseAsync(atHead: false);
        var (orderId, rowVersion) = await SeedAsync(owner, app);

        await using var kernel = NewKernel(app, OrgA);
        await using var fieldService = NewFieldService(kernel, OrgA);
        var commit = () => NewService(kernel, fieldService).CommitAsync(orderId, rowVersion, "inspector-1", "catalog-primary");

        (await commit.Should().ThrowAsync<DbUpdateException>()).WithInnerException<PostgresException>()
            .Which.SqlState.Should().Be(RowSecurityViolation, "the baseline's policy admits only the contractor's own session");
        (await QueryAsync(owner, $"""SELECT "Status" FROM "ServiceOrders" WHERE "Id" = '{orderId}'""")).Should().Equal(FieldWorkStatus.Completed);
        (await QueryAsync(owner, """SELECT count(*)::text FROM field_service.field_contractor_us_postings""")).Should().Equal("1");
    }

    [Theory]
    [InlineData("ord-b", "an order of another organization")]
    [InlineData("ord-c", "the contractor's own order")]
    [InlineData("no-such-order", "an order that does not exist")]
    public async Task APosting_UnderAnotherContractorsName_ForAnOrderNotTheSessions_IsStillRefused(string order, string because)
    {
        var (owner, app) = await NewDatabaseAsync(atHead: true);
        await SeedAsync(owner, app);
        await using var connection = await OpenAsAsync(app, OrgA);

        var forged = async () => await ExecuteAsync(connection,
            $"""
            INSERT INTO field_service.field_contractor_us_postings ("Id", "ServiceOrderId", "ContractorOrganizationId", "ItemCode", "Quantity", "UnitUs", "TotalUs", "MonetaryRate", "TotalBrl", "PostedAtUtc")
            VALUES ('{Guid.NewGuid()}', '{order}', '{OrgC}', '{ItemCode}', 1, 1, 1, 1, 1, now())
            """);

        (await forged.Should().ThrowAsync<PostgresException>(because)).Which.SqlState.Should().Be(RowSecurityViolation);
        (await QueryAsync(owner, """SELECT count(*)::text FROM field_service.field_contractor_us_postings""")).Should().Equal("1");
    }

    // ── XD01-674: the order organization's catalog codes, read by the contractor ──

    [Fact]
    public async Task TheContractor_ReadsTheCodesOfTheOrdersCatalog_ThoughItsSessionReadsNoneOfThatCatalog()
    {
        var (owner, app) = await NewDatabaseAsync(atHead: true);
        var (orderId, _) = await SeedAsync(owner, app);

        await using var kernel = NewKernel(app, OrgC);
        await using var fieldService = NewFieldService(kernel, OrgC);
        var codes = new EFOrderUsCatalogCodes(fieldService);
        var page = await codes.GetPageAsync(orderId, OrgA, null, Now.UtcDateTime, 1, 50);
        var narrowed = await codes.GetPageAsync(orderId, OrgA, "US-XX", Now.UtcDateTime, 1, 50);
        var unknown = await codes.FindUnknownAsync(orderId, OrgA, [ItemCode, "US-NOPE"], Now.UtcDateTime);

        page.TotalCount.Should().Be(1);
        page.Items.Should().Equal(new UsCatalogItemCode(ItemCode, "Poste de concreto"));
        narrowed.TotalCount.Should().Be(0);
        unknown.Should().Equal("US-NOPE");
        await using var asC = await OpenAsAsync(app, OrgC);
        (await QueryAsync(asC, """SELECT count(*)::text FROM field_service."UsCatalogItems" """))
            .Should().Equal(["0"], "the catalog's row-level security admits C's session none of A's rows");
    }

    [Theory]
    [InlineData("ord-b", "an order of another organization")]
    [InlineData("no-such-order", "an order that does not exist")]
    public async Task TheCodes_OfAnOrderNotOfTheNamedOrganization_AreNone(string order, string because)
    {
        var (owner, app) = await NewDatabaseAsync(atHead: true);
        await SeedAsync(owner, app);

        await using var kernel = NewKernel(app, OrgC);
        await using var fieldService = NewFieldService(kernel, OrgC);
        var codes = new EFOrderUsCatalogCodes(fieldService);

        (await codes.GetPageAsync(order, OrgA, null, Now.UtcDateTime, 1, 50)).TotalCount.Should().Be(0, because);
        (await codes.FindUnknownAsync(order, OrgA, [ItemCode], Now.UtcDateTime)).Should().Equal([ItemCode], because);
    }

    // ── Arrangement ───────────────────────────────────────────────────────────

    /// <summary>
    /// A fresh database with this host's kernel chain and the FieldService chain — at its head, or at its baseline only — applied
    /// as the owner, and <see cref="AppRole"/>'s grants on it. Returns the owner's and the role's connection strings.
    /// </summary>
    private async Task<(string Owner, string App)> NewDatabaseAsync(bool atHead)
    {
        var server = await SharedPostgis.GetServerAsync();
        var name = PostgisServer.NewDatabaseName("xd610_fieldservice");
        _databases.TrackName(name);
        var owner = server.ConnectionStringFor(name);

        await using (var kernel = new ServiceOrderDbContext(new DbContextOptionsBuilder<ServiceOrderDbContext>()
            .UseNpgsql(owner, npgsql => npgsql.MigrationsAssembly(MigrationsAssemblyName)).Options))
        {
            await kernel.Database.MigrateAsync();
        }

        await using (var fieldService = new FieldServiceDbContext(new DbContextOptionsBuilder<FieldServiceDbContext>()
            .UseNpgsql(owner, FieldServiceDbContext.ConfigureMigrations).Options))
        {
            var baseline = fieldService.Database.GetMigrations().Single(id => id.EndsWith("_AdoptFieldServiceTables", StringComparison.Ordinal));
            await fieldService.GetService<IMigrator>().MigrateAsync(atHead ? null : baseline);
        }

        await GrantAsync(owner);
        return (owner, new NpgsqlConnectionStringBuilder(owner) { Username = AppRole, Password = AppRolePassword, Pooling = false }.ConnectionString);
    }

    private static async Task GrantAsync(string owner)
    {
        await RoleLock.WaitAsync();
        try
        {
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync();
            await ExecuteAsync(connection,
                $"""
                DO $$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{AppRole}') THEN
                        CREATE ROLE {AppRole} LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{AppRolePassword}';
                    END IF;
                END $$
                """,
                $"GRANT USAGE ON SCHEMA public, field_service TO {AppRole}",
                $"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public, field_service TO {AppRole}",
                $"GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public, field_service TO {AppRole}");
        }
        finally
        {
            RoleLock.Release();
        }
    }

    /// <summary>
    /// As the owner: an order of B, C's own order with C's existing posting, and A's catalog item. As the role, in A's session
    /// through the repository the host uses: A's completed field-work order whose BoQ is one line, contracted to C.
    /// </summary>
    private async Task<(string OrderId, byte[] RowVersion)> SeedAsync(string owner, string app)
    {
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync();
            await ExecuteAsync(connection,
                $$"""
                INSERT INTO "ServiceOrders" ("Id", "Title", "Description", "OrderTypeId", "Status", "Priority", "CreatedBy", "OrganizationId", "CreatedAt", "AttributesJson", "FeatureIdsJson") VALUES
                    ('ord-b', 'B', '', '{{FieldWorkOrderTypes.FieldWorkId}}', 'Completed', 0, 'tester', '{{OrgB}}', now(), '{}', '[]'),
                    ('ord-c', 'C', '', '{{FieldWorkOrderTypes.FieldWorkId}}', 'Completed', 0, 'tester', '{{OrgC}}', now(), '{}', '[]')
                """,
                $$"""
                INSERT INTO field_service.field_contractor_us_postings ("Id", "ServiceOrderId", "ContractorOrganizationId", "ItemCode", "Quantity", "UnitUs", "TotalUs", "MonetaryRate", "TotalBrl", "PostedAtUtc")
                VALUES ('{{ExistingPostingOfC}}', 'ord-c', '{{OrgC}}', '{{ItemCode}}', 1, 3, 3, 85, 255, '2026-12-01 12:00:00+00')
                """,
                $$"""
                INSERT INTO field_service."UsCatalogItems" ("Id", "OrganizationId", "ItemCode", "Description", "Unit", "BaseUsFactor", "RegionalMultiplier", "MonetaryConversionRate", "EffectiveFrom")
                VALUES ('{{Guid.NewGuid()}}', '{{OrgA}}', '{{ItemCode}}', 'Poste de concreto', 'un', 2.5, 1.2, 85, '2026-01-01 00:00:00+00')
                """);
        }

        await using var kernel = NewKernel(app, OrgA);
        var orders = NewOrders(kernel);
        var order = new ServiceOrder
        {
            OrderTypeId = FieldWorkOrderTypes.FieldWorkId,
            Status = FieldWorkStatus.Completed,
            CreatedBy = "tech-1",
            OrganizationId = OrgA,
            CreatedAt = Now.UtcDateTime,
            Attributes = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ServiceOrderBoqAttributes.ContractorOrganizationIdKey] = OrgC.ToString(),
                [ServiceOrderBoqAttributes.BoqLinesKey] = $$"""[{"itemCode":"{{ItemCode}}","quantity":2}]""",
            },
        };
        await orders.AddAsync(order);
        var stored = await orders.GetByIdAsync(order.Id) ?? throw new InvalidOperationException("The seeded order is not readable in its own session.");
        return (stored.Id, stored.RowVersion);
    }

    private static ServiceOrderDbContext NewKernel(string app, Guid organization)
    {
        var tenant = new FixedTenantContext(organization);
        return new ServiceOrderDbContext(
            new DbContextOptionsBuilder<ServiceOrderDbContext>()
                .UseNpgsql(app, npgsql => npgsql.MigrationsAssembly(MigrationsAssemblyName))
                .AddInterceptors(new TenantSessionInterceptor(tenant), new TenantTransactionInterceptor(tenant))
                .Options,
            tenant);
    }

    private static FieldServiceDbContext NewFieldService(ServiceOrderDbContext kernel, Guid organization)
    {
        var tenant = new FixedTenantContext(organization);
        return new FieldServiceDbContext(
            new DbContextOptionsBuilder<FieldServiceDbContext>()
                .UseNpgsql(kernel.Database.GetDbConnection(), FieldServiceDbContext.ConfigureMigrations)
                .AddInterceptors(new TenantSessionInterceptor(tenant), new TenantTransactionInterceptor(tenant))
                .Options,
            tenant,
            new ServiceOrderAmbientTransaction(kernel));
    }

    private ValidatingServiceOrderRepository NewOrders(ServiceOrderDbContext kernel) => new(
        new EFServiceOrderRepository(kernel, orderTypeRegistry: _registry, timeProvider: _clock), _registry, timeProvider: _clock);

    private InspectionCommitService NewService(ServiceOrderDbContext kernel, FieldServiceDbContext fieldService) => new(
        kernel,
        NewOrders(kernel),
        new EFContractorUsPostingRepository(fieldService),
        new EFUsCatalogRepository(fieldService),
        new EFPavingMeasurementRepository(fieldService),
        new EFOutboxStore(kernel, _clock, new ProtobufIntegrationMessageSerializer(), "GeoAssets.FieldService.Server"),
        _registry,
        _clock);

    // ── Plumbing ──────────────────────────────────────────────────────────────

    private static async Task<NpgsqlConnection> OpenAsAsync(string app, Guid organization)
    {
        var connection = new NpgsqlConnection(app);
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"SELECT set_config('app.current_organization_id', '{organization}', false)");
        return connection;
    }

    private static async Task<List<string>> PostingIdsAsync(string app, Guid organization)
    {
        await using var connection = await OpenAsAsync(app, organization);
        return await QueryAsync(connection, """SELECT "Id"::text FROM field_service.field_contractor_us_postings""");
    }

    private static async Task<List<string>> QueryAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return await QueryAsync(connection, sql);
    }

    private static async Task<List<string>> QueryAsync(NpgsqlConnection connection, string sql)
    {
        await using var batch = new NpgsqlBatch(connection) { BatchCommands = { new NpgsqlBatchCommand(sql) } };
        await using var reader = await batch.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync())
            values.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
        return values;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, params string[] statements)
    {
        await using var batch = new NpgsqlBatch(connection);
        foreach (var statement in statements)
            batch.BatchCommands.Add(new NpgsqlBatchCommand(statement));
        await batch.ExecuteNonQueryAsync();
    }
}
