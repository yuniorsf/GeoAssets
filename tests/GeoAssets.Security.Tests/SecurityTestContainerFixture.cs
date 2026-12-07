using GeoAssets.FieldService.Persistence;
using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.NeutralOperator.Persistence;
using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Server;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace GeoAssets.Security.Tests;

/// <summary>
/// The suite's databases on the shared PostGIS server (XD01-525, <see cref="SharedPostgis"/>), through statics rather than
/// xUnit's <c>ICollectionFixture</c>, which requires a <c>public</c> type — conflicting with this project's CA1515 "make it
/// internal". <see cref="EnsureStartedAsync"/> is the one database the row-level-security classes share
/// (<see cref="SharedDatabaseCollection"/>), built by the <b>actual</b> production EF Core migrations for both
/// <see cref="GeoAssetsDbContext"/> (owns <c>geo_entity</c>) and <see cref="ServiceOrderDbContext"/> (owns <c>ServiceOrders</c> — its real migrations live in the <c>GeoAssets.Server</c>
/// assembly, not this one, since <c>Program.cs</c> sets <c>MigrationsAssembly("GeoAssets.Server")</c>)
/// and <see cref="FieldServiceDbContext"/> (XD01-381: the contractor US ledger, US catalog, postings, paving measurements
/// and manhole audits, in schema <c>field_service</c> — the kernel chain no longer holds them, so the vertical's own baseline
/// creates them, row-level security included, after the kernel chain). Every other class takes databases of its own:
/// copies of a migrated template (<see cref="CreateDatabaseAsync"/>) or, for a migration-chain test, a name nothing has
/// created yet (<see cref="NewDatabaseAsync"/>). Every one of them is dropped when the test or class that made it is done
/// (XD01-540, <see cref="SecurityDatabase"/>): the shared one after each class of its collection
/// (<see cref="SharedDatabaseRelease"/>), a class's own after its last test (<see cref="ClassDatabase{TTests}"/>), a
/// test's own by the test.
///
/// Deliberately uses <see cref="DbContext.Database"/>'s <c>MigrateAsync</c> rather than
/// <c>EnsureCreatedAsync</c> plus hand-copied RLS SQL (the pattern every single-table RLS test
/// elsewhere in this repo uses): this suite's whole point is to prove the RLS protecting
/// production tables is actually wired up through real migrations, so a dropped or misconfigured
/// RLS migration must fail this suite, not be silently reapplied by the test itself (XD01-204's
/// AC: "Suite fails loudly if any RLS policy is dropped, misconfigured..."). The templates are built by those same
/// migrations, once per server, and their fingerprint changes with the migrations assemblies.
/// </summary>
internal static class SecurityTestContainerFixture
{
    public const string TenantScopedRole = "security_suite_scoped_role";
    public const string TenantScopedRolePassword = "security_suite_scoped_role";

    /// <summary>The collection of the classes that share <see cref="EnsureStartedAsync"/>'s database and truncate its tables.</summary>
    public const string SharedDatabaseCollection = "SecuritySharedDatabase";

    /// <summary><see cref="GeoAssetsDbContext"/>'s chain.</summary>
    public static readonly DatabaseTemplate GeoAssetsSchema = new("security-geoassets", MigrateGeoAssetsAsync, typeof(GeoAssetsDbContext));

    /// <summary>The kernel's <see cref="GeoIdentityDbContext"/> then <see cref="ServiceOrderDbContext"/> chains.</summary>
    public static readonly DatabaseTemplate ServiceOrderSchema = new("security-service-orders", async connectionString =>
    {
        await MigrateIdentityAsync(connectionString);
        await MigrateServiceOrdersAsync(connectionString);
    }, typeof(GeoIdentityDbContext), typeof(ServiceOrderDbContext), typeof(HttpTenantContext));

    /// <summary>
    /// <see cref="ServiceOrderSchema"/> but for the chain's head, XD01-404's <c>DropNeutralOperatorTablesFromKernel</c>: the
    /// occupancy tables and their policies stay in <c>public</c>, for the facts about those policies.
    /// </summary>
    public static readonly DatabaseTemplate ServiceOrderHoldingTheOccupancyTablesSchema = new("security-so-occupancy", async connectionString =>
    {
        await MigrateIdentityAsync(connectionString);
        await MigrateServiceOrdersHoldingTheOccupancyTablesAsync(connectionString);
    }, typeof(GeoIdentityDbContext), typeof(ServiceOrderDbContext), typeof(HttpTenantContext));

    /// <summary><see cref="ServiceOrderSchema"/>, then the NeutralOperator chain.</summary>
    public static readonly DatabaseTemplate ServiceOrderWithNeutralOperatorSchema = new("security-service-orders-no", async connectionString =>
    {
        await MigrateIdentityAsync(connectionString);
        await MigrateServiceOrdersAsync(connectionString);
        await MigrateNeutralOperatorAsync(connectionString);
    }, typeof(GeoIdentityDbContext), typeof(ServiceOrderDbContext), typeof(HttpTenantContext), typeof(NeutralOperatorDbContext));

    /// <summary><see cref="GeoAssetsDbContext"/>'s chain, then <see cref="ServiceOrderSchema"/>'s.</summary>
    public static readonly DatabaseTemplate KernelSchema = new("security-kernel", async connectionString =>
    {
        await MigrateGeoAssetsAsync(connectionString);
        await MigrateIdentityAsync(connectionString);
        await MigrateServiceOrdersAsync(connectionString);
    }, typeof(GeoAssetsDbContext), typeof(GeoIdentityDbContext), typeof(ServiceOrderDbContext), typeof(HttpTenantContext));

    /// <summary><see cref="KernelSchema"/>, then the NeutralOperator chain.</summary>
    public static readonly DatabaseTemplate KernelWithNeutralOperatorSchema = new("security-kernel-no", async connectionString =>
    {
        await MigrateGeoAssetsAsync(connectionString);
        await MigrateIdentityAsync(connectionString);
        await MigrateServiceOrdersAsync(connectionString);
        await MigrateNeutralOperatorAsync(connectionString);
    }, typeof(GeoAssetsDbContext), typeof(GeoIdentityDbContext), typeof(ServiceOrderDbContext), typeof(HttpTenantContext), typeof(NeutralOperatorDbContext));

    /// <summary><see cref="KernelSchema"/>, then the FieldService chain and <see cref="TenantScopedRole"/>'s grants.</summary>
    private static readonly DatabaseTemplate SharedSchema = new("security-shared", async connectionString =>
    {
        await MigrateGeoAssetsAsync(connectionString);

        // ServiceOrders' real RLS policy's EXISTS clause references "OrganizationGrants"
        // (GeoIdentityDbContext), so that table must exist too before ServiceOrders'
        // migrations can run.
        await MigrateIdentityAsync(connectionString);

        // Up to the migration before the chain's head, XD01-404's DropNeutralOperatorTablesFromKernel: the occupancy tables'
        // policies (pole occupancy, staged changes) stay under test here, in public, where the NeutralOperator chain's
        // baseline adopts them from.
        await MigrateServiceOrdersHoldingTheOccupancyTablesAsync(connectionString);

        // The FieldService vertical's tables (XD01-381) come from its own chain, on the kernel schema it requires.
        await MigrateFieldServiceAsync(connectionString);

        // RLS doesn't restrict a table's owner unless FORCE ROW LEVEL SECURITY is also set
        // (deliberately not set yet on any of these tables — see each RLS migration's own
        // doc comment), so a second, non-owner role is required to actually observe the
        // policies: TenantScopedRole, granted access to every table this suite exercises.
        await using var geoAssets = new GeoAssetsDbContext(BuildGeoAssetsOptions(connectionString));
        await geoAssets.Database.ExecuteSqlRawAsync($"""
            GRANT SELECT, INSERT, UPDATE, DELETE ON geo_entity TO {TenantScopedRole};
            -- geo_entity_attribute's policy reads the parent row in geo_entity (granted
            -- above), which is how an attribute inherits its feature's visibility (XD01-308).
            GRANT SELECT, INSERT, UPDATE, DELETE ON geo_entity_attribute TO {TenantScopedRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON "ServiceOrders" TO {TenantScopedRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON asset_type TO {TenantScopedRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON applied_mutation_batches TO {TenantScopedRole};
            -- The FieldService vertical's tables (XD01-381), in their own schema: owner-only policies that read nothing
            -- but their own table.
            GRANT USAGE ON SCHEMA field_service TO {TenantScopedRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON field_service."ContractorUsLedgerEntries" TO {TenantScopedRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON field_service.field_manhole_audits TO {TenantScopedRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON field_service.field_icerp_paving_measurements TO {TenantScopedRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON field_service."UsCatalogItems" TO {TenantScopedRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON field_service.field_contractor_us_postings TO {TenantScopedRole};
            -- "ServiceOrderTargets"' policy reads the parent row in "ServiceOrders" (already
            -- granted above), which is how a target inherits its order's visibility.
            GRANT SELECT, INSERT, UPDATE, DELETE ON "ServiceOrderTargets" TO {TenantScopedRole};
            -- Pole occupancy (XD01-314): owner-only policies that read nothing but their own table.
            GRANT SELECT, INSERT, UPDATE, DELETE ON field_pole_occupancies TO {TenantScopedRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON field_pole_occupancy_entries TO {TenantScopedRole};
            -- Staged occupancy changes (XD01-315): an owner-only policy whose WITH CHECK reads
            -- the row's target in "ServiceOrderTargets" (granted above).
            GRANT SELECT, INSERT, UPDATE, DELETE ON "ServiceOrderOccupancyChangeSets" TO {TenantScopedRole};
            -- ServiceOrders' RLS policy's EXISTS clause reads "OrganizationGrants" (its
            -- grant-aware exception) — Postgres checks SELECT privilege on every table a
            -- policy references, even for rows that end up not matching.
            GRANT SELECT ON "OrganizationGrants" TO {TenantScopedRole};
            """);
    }, typeof(GeoAssetsDbContext), typeof(GeoIdentityDbContext), typeof(ServiceOrderDbContext), typeof(HttpTenantContext), typeof(FieldServiceDbContext));

    private static readonly SemaphoreSlim StartLock = new(1, 1);
    private static PostgisServer? _server;
    private static SecurityDatabase? _shared;

    /// <summary>
    /// The shared database of <see cref="SharedDatabaseCollection"/>'s classes, created on first use after the last
    /// <see cref="ReleaseSharedDatabaseAsync"/>; <see cref="TenantScopedRole"/> exists once it returns.
    /// </summary>
    public static async Task<string> EnsureStartedAsync()
    {
        await StartLock.WaitAsync();
        try
        {
            if (_shared is not null) return _shared.ConnectionString;

            var server = await ServerAsync();
            _shared = new SecurityDatabase(server, (await server.CreateDatabaseAsync("security_shared", SharedSchema)).Name);
            return _shared.ConnectionString;
        }
        finally
        {
            StartLock.Release();
        }
    }

    /// <summary>Drops the shared database, if any: the next <see cref="EnsureStartedAsync"/> copies a fresh one from its template.</summary>
    public static async Task ReleaseSharedDatabaseAsync()
    {
        await StartLock.WaitAsync();
        try
        {
            if (_shared is null) return;

            await _shared.DisposeAsync();
            _shared = null;
        }
        finally
        {
            StartLock.Release();
        }
    }

    /// <summary>Makes sure <see cref="TenantScopedRole"/> exists on the server — roles belong to the server, not to a database.</summary>
    public static Task EnsureScopedRoleAsync() => ServerAsync();

    /// <summary>A new database of its own copied from <paramref name="template"/>; disposing it drops it.</summary>
    public static async Task<SecurityDatabase> CreateDatabaseAsync(string prefix, DatabaseTemplate template)
    {
        var server = await ServerAsync();
        return new SecurityDatabase(server, (await server.CreateDatabaseAsync(prefix, template)).Name);
    }

    /// <summary>
    /// <paramref name="start"/> over a new database of its own copied from <paramref name="template"/> — what it returns
    /// owns the database from then on; if it throws, the database is dropped.
    /// </summary>
    public static async Task<T> CreateDatabaseAsync<T>(string prefix, DatabaseTemplate template, Func<SecurityDatabase, Task<T>> start)
    {
        ArgumentNullException.ThrowIfNull(start);

        var database = await CreateDatabaseAsync(prefix, template);
        try
        {
            return await start(database);
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// A database nothing has created yet — the migrator creates it, as on a brand-new environment; disposing it drops it
    /// if it was created.
    /// </summary>
    public static async Task<SecurityDatabase> NewDatabaseAsync(string prefix) =>
        new(await ServerAsync(), PostgisServer.NewDatabaseName(prefix));

    /// <summary><paramref name="connectionString"/> signed in as <see cref="TenantScopedRole"/>, pooled like it.</summary>
    public static string AsScopedRole(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString)
        {
            Username = TenantScopedRole,
            Password = TenantScopedRolePassword,
        }.ConnectionString;

    /// <summary>The shared server, with <see cref="TenantScopedRole"/> created on it.</summary>
    private static async Task<PostgisServer> ServerAsync()
    {
        if (Volatile.Read(ref _server) is { } server) return server;

        server = await SharedPostgis.GetServerAsync();
        await server.EnsureRoleAsync(TenantScopedRole, TenantScopedRolePassword);
        Volatile.Write(ref _server, server);
        return server;
    }

    private static async Task MigrateGeoAssetsAsync(string connectionString)
    {
        await using var geoAssets = new GeoAssetsDbContext(BuildGeoAssetsOptions(connectionString));
        await geoAssets.Database.MigrateAsync();
    }

    private static async Task MigrateIdentityAsync(string connectionString)
    {
        await using var identity = new GeoIdentityDbContext(BuildGeoIdentityOptions(connectionString));
        await identity.Database.MigrateAsync();
    }

    private static async Task MigrateServiceOrdersAsync(string connectionString)
    {
        await using var serviceOrders = new ServiceOrderDbContext(BuildServiceOrderOptions(connectionString));
        await serviceOrders.Database.MigrateAsync();
    }

    /// <summary>The kernel's <see cref="ServiceOrderDbContext"/> chain up to the migration before <c>DropNeutralOperatorTablesFromKernel</c> (XD01-404).</summary>
    public static async Task MigrateServiceOrdersHoldingTheOccupancyTablesAsync(string connectionString)
    {
        await using var serviceOrders = new ServiceOrderDbContext(BuildServiceOrderOptions(connectionString));
        var chain = serviceOrders.Database.GetMigrations().ToList();
        var drop = chain.FindIndex(id => id.EndsWith("_DropNeutralOperatorTablesFromKernel", StringComparison.Ordinal));
        await serviceOrders.GetService<IMigrator>().MigrateAsync(chain[drop - 1]);
    }

    public static DbContextOptions<GeoAssetsDbContext> BuildGeoAssetsOptions(string connectionString) =>
        new DbContextOptionsBuilder<GeoAssetsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.UseNetTopologySuite())
            .Options;

    public static DbContextOptions<GeoIdentityDbContext> BuildGeoIdentityOptions(string connectionString) =>
        new DbContextOptionsBuilder<GeoIdentityDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly("GeoAssets.Server"))
            .Options;

    public static DbContextOptions<ServiceOrderDbContext> BuildServiceOrderOptions(string connectionString) =>
        new DbContextOptionsBuilder<ServiceOrderDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly("GeoAssets.Server"))
            .Options;

    /// <summary>The NeutralOperator vertical's context (XD01-380) with its own migrations assembly and history table.</summary>
    public static DbContextOptions<NeutralOperatorDbContext> BuildNeutralOperatorOptions(string connectionString) =>
        new DbContextOptionsBuilder<NeutralOperatorDbContext>()
            .UseNpgsql(connectionString, NeutralOperatorDbContext.ConfigureMigrations)
            .Options;

    /// <summary>Applies the NeutralOperator chain (XD01-380) to <paramref name="connectionString"/>'s database — after the kernel chain, which it requires.</summary>
    public static async Task MigrateNeutralOperatorAsync(string connectionString)
    {
        await using var neutralOperator = new NeutralOperatorDbContext(BuildNeutralOperatorOptions(connectionString));
        await neutralOperator.Database.MigrateAsync();
    }

    /// <summary>The FieldService vertical's context (XD01-381) with its own migrations assembly and history table.</summary>
    public static DbContextOptions<FieldServiceDbContext> BuildFieldServiceOptions(string connectionString) =>
        new DbContextOptionsBuilder<FieldServiceDbContext>()
            .UseNpgsql(connectionString, FieldServiceDbContext.ConfigureMigrations)
            .Options;

    /// <summary>Applies the FieldService chain (XD01-381) to <paramref name="connectionString"/>'s database — after the kernel chain, which it requires.</summary>
    public static async Task MigrateFieldServiceAsync(string connectionString)
    {
        await using var fieldService = new FieldServiceDbContext(BuildFieldServiceOptions(connectionString));
        await fieldService.Database.MigrateAsync();
    }

    public static async Task<NpgsqlConnection> OpenScopedRoleConnectionAsync()
    {
        var connectionString = await EnsureStartedAsync();
        var builder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Username = TenantScopedRole,
            Password = TenantScopedRolePassword,
        };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    public static async Task<NpgsqlConnection> OpenOwnerConnectionAsync()
    {
        var connection = new NpgsqlConnection(await EnsureStartedAsync());
        await connection.OpenAsync();
        return connection;
    }

    public static async Task SetSessionOrganizationAsync(NpgsqlConnection connection, Guid organizationId)
    {
        ArgumentNullException.ThrowIfNull(connection);

        await using var setConfig = connection.CreateCommand();
        setConfig.CommandText = "SELECT set_config('app.current_organization_id', @orgId, false)";
        setConfig.Parameters.Add(new NpgsqlParameter("orgId", organizationId.ToString()));
        await setConfig.ExecuteNonQueryAsync();
    }
}
