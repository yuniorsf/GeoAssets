using FluentAssertions;
using Npgsql;
using Xunit;

namespace GeoAssets.Testing.Postgres.Tests;

/// <summary>
/// The shared PostGIS server of XD01-525 on a real container: owner-tagged databases, templates built once and copied,
/// the multi-database set of a deployment, concurrent role creation and the Respawn reset's keep rules.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class SharedPostgisTests
{
    [Fact]
    public async Task ADatabaseSet_CreatesEveryLogicalDatabaseOfADeployment_WithPostGis_AndDropsThemOnDispose()
    {
        var server = await SharedPostgis.GetServerAsync();

        var set = await server.CreateDatabaseSetAsync(GeoAssetsDatabases.Requests());
        string[] names;
        await using (set)
        {
            set.LogicalNames.Should().BeEquivalentTo(GeoAssetsDatabases.All);
            names = [.. GeoAssetsDatabases.All.Select(logical => set[logical].Name)];
            names.Should().OnlyHaveUniqueItems();

            foreach (var logical in GeoAssetsDatabases.All)
            {
                set[logical].Name.Should().Contain(logical);
                set[logical].Name.Length.Should().BeLessThanOrEqualTo(63);
                (await ScalarAsync(set.ConnectionString(logical), new NpgsqlCommand("SELECT current_database()"))).Should().Be(set[logical].Name);
                (await ScalarAsync(set.ConnectionString(logical), new NpgsqlCommand("SELECT extversion FROM pg_extension WHERE extname = 'postgis'")))
                    .Should().StartWith("3.5");
            }
        }

        foreach (var name in names) (await ExistsAsync(server, name)).Should().BeFalse();
        var act = () => set["geoassets_unknown"];
        act.Should().Throw<KeyNotFoundException>();
    }

    [Fact]
    public async Task ATemplate_IsBuiltAtMostOnce_AndEveryDatabaseCreatedFromItIsACopyOfIt()
    {
        var server = await SharedPostgis.GetServerAsync();
        var builds = 0;
        var template = new DatabaseTemplate("lib-test-copy", async connectionString =>
        {
            Interlocked.Increment(ref builds);
            await ExecuteAsync(connectionString, new NpgsqlCommand("CREATE TABLE seeded (id int PRIMARY KEY); INSERT INTO seeded VALUES (1), (2);"));
        });

        await using var first = await server.CreateDatabaseAsync("copy", template);
        var buildsForTheFirst = builds;
        await using var second = await server.CreateDatabaseAsync("copy", template);

        buildsForTheFirst.Should().BeLessThanOrEqualTo(1, "a reused server may hold the template from an earlier run already");
        builds.Should().Be(buildsForTheFirst, "the second database is copied from the template built for the first");
        (await ScalarAsync(first.ConnectionString, new NpgsqlCommand("SELECT count(*)::text FROM seeded"))).Should().Be("2");
        await ExecuteAsync(first.ConnectionString, new NpgsqlCommand("INSERT INTO seeded VALUES (3)"));
        (await ScalarAsync(second.ConnectionString, new NpgsqlCommand("SELECT count(*)::text FROM seeded"))).Should().Be("2", "each copy is a database of its own");
        (await ScalarAsync(server.AdminConnectionString, new NpgsqlCommand("SELECT datallowconn::text FROM pg_database WHERE datname = @name") { Parameters = { new("name", template.DatabaseName) } }))
            .Should().Be("false", "nobody connects to a template, so it can always be copied");
        first.Name.Should().StartWith("gt").And.Contain("_copy_");
    }

    [Fact]
    public async Task EnsureRoleAsync_IsSafeToCallConcurrently_AndTheRoleCanSignIn()
    {
        var server = await SharedPostgis.GetServerAsync();
        var role = $"lib_test_role_{Guid.NewGuid():N}"[..24];

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => server.EnsureRoleAsync(role, "secret")));
        await server.EnsureRoleAsync(role, "secret");

        (await ScalarAsync(PostgisServer.WithRole(server.AdminConnectionString, role, "secret"), new NpgsqlCommand("SELECT current_user::text"))).Should().Be(role);
    }

    [Fact]
    public async Task AReset_EmptiesWhatTestsWrote_AndKeepsMigrationHistory_SeededRows_PostGis_AndRowLevelSecurity()
    {
        var server = await SharedPostgis.GetServerAsync();
        await using var database = await server.CreateDatabaseAsync("reset", postgis: true);
        await ExecuteAsync(database.ConnectionString, new NpgsqlCommand("""
            CREATE SCHEMA vertical;
            CREATE TABLE "__EFMigrationsHistory" ("MigrationId" text PRIMARY KEY);
            CREATE TABLE vertical."__EFMigrationsHistory_vertical" ("MigrationId" text PRIMARY KEY);
            INSERT INTO "__EFMigrationsHistory" VALUES ('20260101000000_Initial');
            INSERT INTO vertical."__EFMigrationsHistory_vertical" VALUES ('20260101000000_Vertical');
            CREATE TABLE permissions (code text PRIMARY KEY);
            INSERT INTO permissions VALUES ('features:read');
            CREATE TABLE orders (id int PRIMARY KEY, permission text REFERENCES permissions (code));
            CREATE TABLE vertical.targets (id int PRIMARY KEY, order_id int REFERENCES orders (id));
            CREATE TABLE explicitly_kept (id int PRIMARY KEY);
            ALTER TABLE orders ENABLE ROW LEVEL SECURITY;
            CREATE POLICY orders_policy ON orders USING (true);
            """));
        var reset = await DatabaseReset.CreateAsync(database.ConnectionString, ["public.explicitly_kept"]);
        await ExecuteAsync(database.ConnectionString, new NpgsqlCommand("""
            INSERT INTO orders VALUES (1, 'features:read');
            INSERT INTO vertical.targets VALUES (1, 1);
            INSERT INTO explicitly_kept VALUES (1);
            """));

        await reset.ResetAsync();

        reset.EmptiedTables.Should().BeEquivalentTo("public.orders", "vertical.targets");
        reset.KeptTables.Should().Contain(["public.__EFMigrationsHistory", "vertical.__EFMigrationsHistory_vertical", "public.permissions", "public.spatial_ref_sys", "public.explicitly_kept"]);
        (await ScalarAsync(database.ConnectionString, new NpgsqlCommand("SELECT count(*)::text FROM orders"))).Should().Be("0");
        (await ScalarAsync(database.ConnectionString, new NpgsqlCommand("SELECT count(*)::text FROM vertical.targets"))).Should().Be("0");
        (await ScalarAsync(database.ConnectionString, new NpgsqlCommand("SELECT count(*)::text FROM explicitly_kept"))).Should().Be("1");
        (await ScalarAsync(database.ConnectionString, new NpgsqlCommand("SELECT count(*)::text FROM permissions"))).Should().Be("1");
        (await ScalarAsync(database.ConnectionString, new NpgsqlCommand("""SELECT count(*)::text FROM "__EFMigrationsHistory" """))).Should().Be("1");
        (await ScalarAsync(database.ConnectionString, new NpgsqlCommand("""SELECT count(*)::text FROM vertical."__EFMigrationsHistory_vertical" """))).Should().Be("1");
        (await ScalarAsync(database.ConnectionString, new NpgsqlCommand("SELECT (count(*) > 0)::text FROM spatial_ref_sys"))).Should().Be("true");
        (await ScalarAsync(database.ConnectionString, new NpgsqlCommand("SELECT relrowsecurity::text FROM pg_class WHERE relname = 'orders'"))).Should().Be("true");
        (await ScalarAsync(database.ConnectionString, new NpgsqlCommand("SELECT count(*)::text FROM pg_policies WHERE policyname = 'orders_policy'"))).Should().Be("1");
    }

    private static async Task<bool> ExistsAsync(PostgisServer server, string database) =>
        string.Equals(
            await ScalarAsync(server.AdminConnectionString, new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @name)::text") { Parameters = { new("name", database) } }),
            "true",
            StringComparison.Ordinal);

    private static async Task<string?> ScalarAsync(string connectionString, NpgsqlCommand command)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using (command)
        {
            command.Connection = connection;
            return (await command.ExecuteScalarAsync())?.ToString();
        }
    }

    private static async Task ExecuteAsync(string connectionString, NpgsqlCommand command)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using (command)
        {
            command.Connection = connection;
            await command.ExecuteNonQueryAsync();
        }
    }
}
