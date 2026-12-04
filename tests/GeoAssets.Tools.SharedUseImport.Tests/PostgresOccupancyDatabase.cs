using GeoAssets.NeutralOperator.Persistence;
using GeoAssets.Testing.Postgres;
using GeoAssets.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

[assembly: TestFramework(ProcessDatabasesTestFramework.TypeName, ProcessDatabasesTestFramework.AssemblyName)]

namespace GeoAssets.Tools.SharedUseImport.Tests;

/// <summary>
/// The project's one database, created on first use on the shared PostGIS server (XD01-525, <see cref="SharedPostgis"/>)
/// as a copy of <see cref="Schema"/>.
/// The kernel schema comes from the EF model (<c>EnsureCreated</c>), the occupancy tables from the NeutralOperator migrations; those migrations and their
/// row-level security are exercised by GeoAssets.Security.Tests. The database is dropped when the test process exits
/// (<see cref="ProcessDatabases"/>, XD01-564).
/// </summary>
internal static class PostgresOccupancyDatabase
{
    private static readonly DatabaseTemplate Schema = new("shared-use-import", async connectionString =>
    {
        await using (var db = new ServiceOrderDbContext(new DbContextOptionsBuilder<ServiceOrderDbContext>().UseNpgsql(connectionString).Options))
            await db.Database.EnsureCreatedAsync();

        // The occupancy tables are the NeutralOperator chain's (XD01-380), applied over the kernel schema just created.
        await using (var neutralOperator = new NeutralOperatorDbContext(
            new DbContextOptionsBuilder<NeutralOperatorDbContext>().UseNpgsql(connectionString, NeutralOperatorDbContext.ConfigureMigrations).Options))
            await neutralOperator.Database.MigrateAsync();
    }, typeof(ServiceOrderDbContext), typeof(NeutralOperatorDbContext));

    private static readonly SemaphoreSlim StartLock = new(1, 1);
    private static string? _connectionString;

    public static async Task<string> EnsureCreatedAsync()
    {
        await StartLock.WaitAsync();
        try
        {
            _connectionString ??= (await ProcessDatabases.CreateAsync("shared_use_import", Schema)).ConnectionString;
            return _connectionString;
        }
        finally
        {
            StartLock.Release();
        }
    }
}
