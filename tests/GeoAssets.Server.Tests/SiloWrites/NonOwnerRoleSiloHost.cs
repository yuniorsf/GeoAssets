using GeoAssets.Server.Tests.Routing;
using GeoAssets.Testing.Postgres;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace GeoAssets.Server.Tests.SiloWrites;

/// <summary>
/// XD01-601: the real kernel host configured as <see cref="SiloWritesHost"/>'s distributor silo, on a database of its own,
/// connecting as <see cref="AppRole"/> — a login that is neither a superuser nor the tables' owner and has
/// <c>NOBYPASSRLS</c>, granted what production grants the hosts' role (DML on every table, its sequences, the schemas) —
/// so every row-level security policy applies to every read and write the host makes. The chains are applied by the
/// owner first, as the migration Jobs do. <see cref="NonOwnerRoleSiloHostContext.ConnectionString"/> is the owner's, for
/// the tests' own checks.
/// </summary>
internal static class NonOwnerRoleSiloHost
{
    /// <summary>Shares <see cref="SiloWritesHost"/>'s collection: its callers and grants are the same static doubles.</summary>
    public const string CollectionName = SiloWritesHost.CollectionName;

    public const string AppRole = "xd601_kernel_app";

    private const string AppRolePassword = "xd601_kernel_app";

    /// <summary>What production grants the hosts' role, on every schema the chains create (XD01-601, the Helm READMEs).</summary>
    private const string GrantSql = $"""
        DO $$
        BEGIN
            CREATE ROLE {AppRole} LOGIN PASSWORD '{AppRolePassword}' NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
        EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL;
        END
        $$;

        DO $$
        DECLARE
            schema_name text;
        BEGIN
            FOR schema_name IN
                SELECT n.nspname FROM pg_namespace n
                WHERE n.nspname NOT LIKE 'pg\_%' AND n.nspname <> 'information_schema'
            LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA %I TO {AppRole}', schema_name);
                EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA %I TO {AppRole}', schema_name);
                EXECUTE format('GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA %I TO {AppRole}', schema_name);
            END LOOP;
        END
        $$;
        """;

    private static readonly SemaphoreSlim StartLock = new(1, 1);
    private static NonOwnerRoleSiloHostContext? _context;

    public static async Task<NonOwnerRoleSiloHostContext> GetAsync()
    {
        await StartLock.WaitAsync();
        try
        {
            if (_context is { } existing)
            {
                return existing;
            }

            var ownerConnectionString = await ServerHostFixture.CreateKernelDatabaseAsync("non_owner_role");
            await using (var owner = new NpgsqlConnection(ownerConnectionString))
            {
                await owner.OpenAsync();
                await using var grant = new NpgsqlCommand(GrantSql, owner);
                await grant.ExecuteNonQueryAsync();
            }

            var appConnectionString = new NpgsqlConnectionStringBuilder(ownerConnectionString)
            {
                Username = AppRole,
                Password = AppRolePassword,
            }.ConnectionString;
            var factory = ProcessDatabases.DisposeAtExit(
                ServerHostFixture.UnstartedFactoryOn(appConnectionString, "postgres-spatial").WithWebHostBuilder(SiloWritesHost.ConfigureSilo));

            _context = new NonOwnerRoleSiloHostContext(factory.CreateClient(), ownerConnectionString, appConnectionString, factory.Services);
            return _context;
        }
        finally
        {
            StartLock.Release();
        }
    }
}
