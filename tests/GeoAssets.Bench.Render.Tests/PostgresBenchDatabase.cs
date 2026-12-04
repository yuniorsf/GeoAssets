using GeoAssets.Provider.PostgreSQL.Data;
using GeoAssets.Testing.Postgres;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

[assembly: TestFramework(ProcessDatabasesTestFramework.TypeName, ProcessDatabasesTestFramework.AssemblyName)]

namespace GeoAssets.Bench.Render.Tests;

/// <summary>
/// The project's one database, created on first use on the shared PostGIS server (XD01-525, <see cref="SharedPostgis"/>)
/// as a copy of <see cref="Seeded"/>: <c>GeoAssetsDbContext</c>'s whole migration chain applied — the schema the tool's
/// instructions have <c>dotnet ef database update</c> apply — and the tool's dataset seeded at <see cref="FeatureCount"/>
/// features (enough to cross the endpoint's 10,000 cap). On a reused server the seeded template survives between runs; the
/// database itself is dropped when the test process exits (<see cref="ProcessDatabases"/>, XD01-564).
/// </summary>
internal static class PostgresBenchDatabase
{
    public const int FeatureCount = 12_000;

    private static readonly DatabaseTemplate Seeded = new("bench-render-seeded", async connectionString =>
    {
        await using (var db = new GeoAssetsDbContext(CreateOptions(connectionString)))
            await db.Database.MigrateAsync();

        await using var dataSource = CreateDataSource(connectionString);
        await new DatasetSeeder(dataSource, TimeProvider.System, TextWriter.Null)
            .SeedAsync(new DatasetGenerator(DatasetGenerator.DefaultSeed), FeatureCount, CancellationToken.None);
    }, typeof(GeoAssetsDbContext), typeof(DatasetSeeder));

    private static readonly SemaphoreSlim StartLock = new(1, 1);
    private static string? _connectionString;

    public static async Task<string> EnsureSeededAsync()
    {
        await StartLock.WaitAsync();
        try
        {
            _connectionString ??= (await ProcessDatabases.CreateAsync("render_bench", Seeded)).ConnectionString;
            return _connectionString;
        }
        finally
        {
            StartLock.Release();
        }
    }

    public static DbContextOptions<GeoAssetsDbContext> CreateOptions(string connectionString) =>
        new DbContextOptionsBuilder<GeoAssetsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.UseNetTopologySuite())
            .Options;

    public static NpgsqlDataSource CreateDataSource(string connectionString)
    {
        var builder = new NpgsqlDataSourceBuilder(connectionString);
        builder.UseNetTopologySuite();
        return builder.Build();
    }
}
