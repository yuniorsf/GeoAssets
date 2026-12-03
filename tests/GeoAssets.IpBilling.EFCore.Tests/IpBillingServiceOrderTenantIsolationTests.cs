using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.IpBilling.Persistence;
using GeoAssets.IpBilling.Workflow;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace GeoAssets.IpBilling.EFCore.Tests;

/// <summary>
/// XD01-561: <c>GeoAssets.IpBilling.Server</c>'s workflow store as the host composes it — <c>AddKernelTenantContext</c> and
/// <c>AddTenantScopedWorkflowPersistence</c> over its own <see cref="ServiceOrderDbContext"/> chain — stamps every connection
/// and transaction with the caller's organization, so the chain's row-level security really isolates organizations once the
/// host connects as a role that neither owns the tables nor bypasses RLS: an order created under organization A carries A,
/// and organization B's callers neither read nor change it — through the repository or raw SQL. One migrated database of
/// this class on the shared PostGIS server (XD01-525, <see cref="SharedPostgis"/>) and one <c>NOSUPERUSER NOBYPASSRLS</c>
/// role, both dropped at the end.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class IpBillingServiceOrderTenantIsolationTests
    : IClassFixture<IpBillingServiceOrderTenantIsolationTests.TenantIsolationDatabase>
{
    private const string MigrationsAssemblyName = "GeoAssets.IpBilling.Server";

    private const string RowLevelSecurityViolation = "42501";

    private static readonly DateTime CreatedAt = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task AnOrderCreatedUnderOrganizationA_CarriesA_AndIsVisibleToA()
    {
        var database = await TenantIsolationDatabase.GetAsync();
        var a = Guid.NewGuid();
        var id = await CreateOrderAsync(database, a);

        (await database.StoredOrganizationAsync(id)).Should().Be(a);
        await using var scope = database.ScopeOf(a);
        var repository = Repository(scope);
        (await repository.GetByIdAsync(id)).Should().NotBeNull().And.Match<ServiceOrder>(o => o.OrganizationId == a);
        (await repository.GetAllAsync()).Select(o => o.Id).Should().Equal(id);
        (await repository.GetByOrderTypeAsync(IpBillingOrderTypes.LevantamentoId)).Select(o => o.Id).Should().Equal(id);
    }

    [Fact]
    public async Task AnOrderOfOrganizationA_IsNotReturnedToOrganizationB_EvenWhereTheRepositoryIgnoresItsQueryFilter()
    {
        var database = await TenantIsolationDatabase.GetAsync();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var id = await CreateOrderAsync(database, a);

        await using var scope = database.ScopeOf(b);
        var repository = Repository(scope);

        (await repository.GetAllAsync()).Should().BeEmpty();
        (await repository.GetByOrderTypeAsync(IpBillingOrderTypes.LevantamentoId)).Should().BeEmpty();
        (await repository.GetByIdAsync(id)).Should().BeNull(
            "GetByIdAsync ignores the EF query filter, so only row-level security under B's stamped session can hide A's order");
    }

    [Fact]
    public async Task RawSqlThroughTheNonOwnerRole_SeesAndChangesNoRowOfAnotherOrganization_ButItsOwn()
    {
        var database = await TenantIsolationDatabase.GetAsync();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var id = await CreateOrderAsync(database, a);

        await using (var scope = database.ScopeOf(b))
        {
            var db = scope.ServiceProvider.GetRequiredService<ServiceOrderDbContext>();
            (await CurrentSettingAsync(db)).Should().Be(b.ToString());
            (await CountAsync(db, id)).Should().Be(0);
            (await RenameAsync(db, id, "changed by B")).Should().Be(0);
        }

        await using (var scope = database.ScopeOf(a))
        {
            var db = scope.ServiceProvider.GetRequiredService<ServiceOrderDbContext>();
            (await CurrentSettingAsync(db)).Should().Be(a.ToString());
            (await CountAsync(db, id)).Should().Be(1);
            (await RenameAsync(db, id, "changed by A")).Should().Be(1);
        }

        (await database.StoredTitleAsync(id)).Should().Be("changed by A");
    }

    [Fact]
    public async Task ATransaction_IsReStampedWithTheCallersOrganization_OverASessionLeftOnAnother()
    {
        var database = await TenantIsolationDatabase.GetAsync();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var id = await CreateOrderAsync(database, a);

        await using var scope = database.ScopeOf(b);
        var db = scope.ServiceProvider.GetRequiredService<ServiceOrderDbContext>();
        await db.Database.OpenConnectionAsync();
        await db.Database.SqlQuery<string>(
            $"""SELECT set_config('app.current_organization_id', {a.ToString()}, false) AS "Value" """).SingleAsync();
        (await CountAsync(db, id)).Should().Be(1, "the session was left stamped with A, as a multiplexed connection can be");

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            (await CurrentSettingAsync(db)).Should().Be(b.ToString());
            (await CountAsync(db, id)).Should().Be(0);
            (await RenameAsync(db, id, "changed by B")).Should().Be(0);
            await transaction.CommitAsync();
        }

        (await CurrentSettingAsync(db)).Should().Be(a.ToString(), "the transaction's stamp is local to it");
        await db.Database.CloseConnectionAsync();
    }

    [Fact]
    public async Task AnOrderStatingOrganizationA_WrittenUnderOrganizationB_IsRefusedByRowLevelSecurity()
    {
        var database = await TenantIsolationDatabase.GetAsync();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await using var scope = database.ScopeOf(b);

        var act = () => Repository(scope).AddAsync(NewOrder(a));

        (await act.Should().ThrowAsync<DbUpdateException>())
            .WithInnerException<PostgresException>().Which.SqlState.Should().Be(RowLevelSecurityViolation);
    }

    private static async Task<string> CreateOrderAsync(IsolatedStore database, Guid organization)
    {
        await using var scope = database.ScopeOf(organization);
        var tenant = scope.ServiceProvider.GetRequiredService<ITenantContext>();
        var order = ServiceOrderOrganization.ForCreation(NewOrder(Guid.Empty), tenant.CurrentOrganizationId);
        await Repository(scope).AddAsync(order);
        return order.Id;
    }

    private static ServiceOrder NewOrder(Guid organization) => new()
    {
        Id = Guid.NewGuid().ToString(),
        OrderTypeId = IpBillingOrderTypes.LevantamentoId,
        Title = "Levantamento",
        Status = IpBillingWorkflowGraph.Carregado,
        CreatedBy = "tester",
        CreatedAt = CreatedAt,
        OrganizationId = organization,
        Attributes = new Dictionary<string, string>(StringComparer.Ordinal) { ["scopeId"] = "3550308" },
    };

    private static EFServiceOrderRepository Repository(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<EFServiceOrderRepository>();

    private static Task<string> CurrentSettingAsync(ServiceOrderDbContext db) =>
        db.Database.SqlQuery<string>($"""SELECT current_setting('app.current_organization_id') AS "Value" """).SingleAsync();

    private static Task<int> CountAsync(ServiceOrderDbContext db, string id) =>
        db.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM "ServiceOrders" WHERE "Id" = {id}""").SingleAsync();

    private static Task<int> RenameAsync(ServiceOrderDbContext db, string id, string title) =>
        db.Database.ExecuteSqlAsync($"""UPDATE "ServiceOrders" SET "Title" = {title} WHERE "Id" = {id}""");

    /// <summary>
    /// The class's <see cref="IsolatedStore"/>, made on first use (<see cref="GetAsync"/>) and shared by its tests, dropped once
    /// the class is done (XD01-540): xUnit disposes this fixture after the class's last test. No test constructor takes it.
    /// </summary>
    private sealed class TenantIsolationDatabase : IAsyncLifetime
    {
        private static readonly SemaphoreSlim Lock = new(1, 1);
        private static IsolatedStore? _store;

        public static async Task<IsolatedStore> GetAsync()
        {
            await Lock.WaitAsync();
            try
            {
                return _store ??= await IsolatedStore.CreateAsync();
            }
            finally
            {
                Lock.Release();
            }
        }

        public Task InitializeAsync() => Task.CompletedTask;

        public async Task DisposeAsync()
        {
            await Lock.WaitAsync();
            try
            {
                if (_store is not null) await _store.DisposeAsync();
                _store = null;
            }
            finally
            {
                Lock.Release();
            }
        }
    }

    /// <summary>
    /// A database with <see cref="IpBillingDbContext"/>'s and then <see cref="ServiceOrderDbContext"/>'s chain applied (the
    /// order <c>deploy/server/README.md</c> documents), a login role that neither owns its tables nor bypasses row-level
    /// security, and the host's workflow store composed over that role's connection; disposing it drops the database and the role.
    /// </summary>
    private sealed class IsolatedStore : IAsyncDisposable
    {
        private readonly PostgisServer _server;
        private readonly string _name = PostgisServer.NewDatabaseName("ipbilling_so_rls");
        private readonly string _role = $"ipb_rls_{Guid.NewGuid().ToString("N")[..16]}";
        private ServiceProvider? _services;

        private IsolatedStore(PostgisServer server) => _server = server;

        private string AdminConnectionString => _server.ConnectionStringFor(_name, pooling: false);

        public static async Task<IsolatedStore> CreateAsync()
        {
            var store = new IsolatedStore(await SharedPostgis.GetServerAsync());
            try
            {
                await store.PrepareAsync();
                return store;
            }
            catch
            {
                await store.DisposeAsync();
                throw;
            }
        }

        /// <summary>A unit of work of a caller the kernel places in <paramref name="organization"/>.</summary>
        public AsyncServiceScope ScopeOf(Guid organization)
        {
            var scope = _services!.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<KernelCallerOrganization>().Resolve(organization);
            return scope;
        }

        /// <summary>The order's stored organization, read as the superuser (no row-level security).</summary>
        public async Task<Guid> StoredOrganizationAsync(string id)
        {
            await using var db = AdminContext();
            return await db.Database.SqlQuery<Guid>($"""SELECT "OrganizationId" AS "Value" FROM "ServiceOrders" WHERE "Id" = {id}""").SingleAsync();
        }

        /// <summary>The order's stored title, read as the superuser (no row-level security).</summary>
        public async Task<string> StoredTitleAsync(string id)
        {
            await using var db = AdminContext();
            return await db.Database.SqlQuery<string>($"""SELECT "Title" AS "Value" FROM "ServiceOrders" WHERE "Id" = {id}""").SingleAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (_services is not null) await _services.DisposeAsync();
            try
            {
                await _server.DropDatabaseAsync(_name);
            }
            finally
            {
                await _server.ExecuteAsync($"""DROP ROLE IF EXISTS "{_role}" """);
            }
        }

        private async Task PrepareAsync()
        {
            await using (var ipBilling = new IpBillingDbContext(new DbContextOptionsBuilder<IpBillingDbContext>()
                .UseNpgsql(AdminConnectionString, npgsql => npgsql.MigrationsAssembly(MigrationsAssemblyName)).Options))
                await ipBilling.Database.MigrateAsync();
            await using (var serviceOrders = AdminContext())
            {
                await serviceOrders.Database.MigrateAsync();
                await _server.ExecuteAsync($"""CREATE ROLE "{_role}" LOGIN PASSWORD '{_role}' NOSUPERUSER NOBYPASSRLS""");
                var grants =
                    $"""
                    GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO "{_role}";
                    GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO "{_role}";
                    """;
                await serviceOrders.Database.ExecuteSqlRawAsync(grants);
            }

            var services = new ServiceCollection();
            services.AddKernelTenantContext();
            services.AddTenantScopedWorkflowPersistence(
                PostgisServer.WithRole(AdminConnectionString, _role, _role), MigrationsAssemblyName);
            _services = services.BuildServiceProvider(validateScopes: true);
        }

        private ServiceOrderDbContext AdminContext() =>
            new(new DbContextOptionsBuilder<ServiceOrderDbContext>()
                .UseNpgsql(AdminConnectionString, npgsql => npgsql.MigrationsAssembly(MigrationsAssemblyName))
                .Options);
    }
}
