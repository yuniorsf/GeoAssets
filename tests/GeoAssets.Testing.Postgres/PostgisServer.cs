using System.Collections.Concurrent;
using Npgsql;

namespace GeoAssets.Testing.Postgres;

/// <summary>
/// A PostGIS server of the tests (<see cref="SharedPostgis.GetServerAsync"/>): databases of their own for classes and tests —
/// empty or copied from a migrated <see cref="DatabaseTemplate"/> — named after the process that owns them, sets of named
/// databases (<see cref="CreateDatabaseSetAsync"/>) and cluster-wide roles. Everything it creates is safe to run from many
/// processes at once, as the test projects of one <c>dotnet test</c> run do on a reused container.
/// </summary>
public sealed class PostgisServer
{
    /// <summary>The maintenance database every server connection starts from.</summary>
    public const string MaintenanceDatabase = "postgres";

    /// <summary>A template unused this long (by any run) is dropped by the next process that prepares the server.</summary>
    private static readonly TimeSpan TemplateRetention = TimeSpan.FromDays(7);

    private const string TemplateRegistry = "geoassets_testing_templates";
    private const string ApplicationRole = "geoassets_app";
    private const int MaxIdentifierLength = 63;

    private readonly ConcurrentDictionary<string, Lazy<Task>> _templates = new(StringComparer.Ordinal);

    internal PostgisServer(string connectionString)
    {
        AdminConnectionString = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Database = MaintenanceDatabase,
            Pooling = false,
        }.ConnectionString;
    }

    /// <summary>The superuser's unpooled connection string to <see cref="MaintenanceDatabase"/>.</summary>
    public string AdminConnectionString { get; }

    /// <summary>The superuser's connection string to <paramref name="database"/>.</summary>
    public string ConnectionStringFor(string database, bool pooling = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        return new NpgsqlConnectionStringBuilder(AdminConnectionString) { Database = database, Pooling = pooling }.ConnectionString;
    }

    /// <summary><paramref name="connectionString"/> signed in as <paramref name="username"/> instead.</summary>
    public static string WithRole(string connectionString, string username, string password, bool pooling = false) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Username = username, Password = password, Pooling = pooling }.ConnectionString;

    /// <summary>
    /// A new database name owned by this process (<c>gt{pid}x{start}_{prefix}_{random}</c>), not created yet — for a test
    /// whose code under test creates the database itself (<c>MigrateAsync</c> on a brand-new environment).
    /// </summary>
    public static string NewDatabaseName(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

        const int RandomLength = 10;
        var safe = new string([.. prefix.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_')]);
        var room = MaxIdentifierLength - DatabaseOwner.Current.Length - 2 - RandomLength;
        if (safe.Length > room) safe = safe[..room];
        return $"{DatabaseOwner.Current}_{safe}_{Guid.NewGuid().ToString("N")[..RandomLength]}";
    }

    /// <summary>
    /// Creates a database owned by this process — a copy of <paramref name="template"/> (built first if the server lacks
    /// it), else empty, with PostGIS when <paramref name="postgis"/> — and returns it; disposing it drops it.
    /// </summary>
    public async Task<PostgisDatabase> CreateDatabaseAsync(
        string prefix, DatabaseTemplate? template = null, bool postgis = false, CancellationToken cancellationToken = default)
    {
        var name = NewDatabaseName(prefix);
        await CreateNamedDatabaseAsync(name, template, postgis, cancellationToken);
        return new PostgisDatabase(this, name);
    }

    /// <summary>
    /// Creates one database per request (concurrently), each named after its <see cref="DatabaseRequest.LogicalName"/> —
    /// e.g. <see cref="GeoAssetsDatabases.Kernel"/> — and owned by this process; disposing the set drops them all.
    /// </summary>
    public async Task<PostgisDatabaseSet> CreateDatabaseSetAsync(IEnumerable<DatabaseRequest> requests, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var list = requests.ToList();
        if (list.Count == 0) throw new ArgumentException("A database set needs at least one database.", nameof(requests));
        if (list.Select(r => r.LogicalName).Distinct(StringComparer.Ordinal).Count() != list.Count)
            throw new ArgumentException("Every database of a set needs a logical name of its own.", nameof(requests));

        var databases = await Task.WhenAll(list.Select(r => CreateDatabaseAsync(r.LogicalName, r.Template, r.PostGis, cancellationToken)));
        return new PostgisDatabaseSet(list.Zip(databases, (request, database) => (request.LogicalName, database)));
    }

    /// <summary>Builds <paramref name="template"/> on the server unless it is already there; returns its database name.</summary>
    public async Task<string> EnsureTemplateAsync(DatabaseTemplate template, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);

        var ensured = _templates.GetOrAdd(template.DatabaseName, _ => new Lazy<Task>(() => BuildTemplateAsync(template)));
        try
        {
            await ensured.Value.WaitAsync(cancellationToken);
        }
        catch when (ensured.Value.IsFaulted)
        {
            _templates.TryRemove(new KeyValuePair<string, Lazy<Task>>(template.DatabaseName, ensured));
            throw;
        }

        return template.DatabaseName;
    }

    /// <summary>Creates the login role <paramref name="role"/> unless it exists — safely from concurrent processes.</summary>
    public Task EnsureRoleAsync(string role, string password, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentNullException.ThrowIfNull(password);

        return ExecuteAsync(
            $"""
            DO $$
            BEGIN
                PERFORM pg_advisory_xact_lock(hashtextextended('geoassets-testing-role:{role}', 0));
                IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{role}') THEN
                    CREATE ROLE "{role}" LOGIN PASSWORD '{password.Replace("'", "''", StringComparison.Ordinal)}';
                END IF;
            EXCEPTION WHEN duplicate_object OR unique_violation THEN
                NULL;
            END $$;
            """,
            cancellationToken);
    }

    /// <summary>Drops <paramref name="database"/> if it exists, closing its sessions.</summary>
    public Task DropDatabaseAsync(string database, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);

        using (var pooled = new NpgsqlConnection(ConnectionStringFor(database))) NpgsqlConnection.ClearPool(pooled);
        return ExecuteAsync($"""DROP DATABASE IF EXISTS "{database}" WITH (FORCE)""", cancellationToken);
    }

    /// <summary>
    /// <see cref="DropDatabaseAsync"/> without awaiting anything — for <see cref="ProcessDatabases"/>' process-exit handler,
    /// which runs synchronously.
    /// </summary>
    internal void DropDatabase(string database)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);

        using (var pooled = new NpgsqlConnection(ConnectionStringFor(database))) NpgsqlConnection.ClearPool(pooled);
        using var connection = new NpgsqlConnection(AdminConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand($"""DROP DATABASE IF EXISTS "{database}" WITH (FORCE)""", connection);
        command.ExecuteNonQuery();
    }

    /// <summary>Runs <paramref name="sql"/> on <see cref="MaintenanceDatabase"/> as the superuser.</summary>
    public async Task ExecuteAsync(string sql, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);

        await using var connection = new NpgsqlConnection(AdminConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Once per process: the application role the GeoAssets migrations grant to, the template registry, and — on a reused
    /// server — the databases of test processes that are gone and the templates no run used for <see cref="TemplateRetention"/>.
    /// </summary>
    internal async Task PrepareAsync()
    {
        await using var connection = new NpgsqlConnection(AdminConnectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, "SELECT pg_advisory_lock(hashtextextended('geoassets-testing-prepare', 0))");
        try
        {
            // GeoAssetsDbContext's migrations create this role with a check-then-create that is not atomic: two chains migrating
            // at once on one server (two templates, or a template and a migration test) would race on pg_authid. Created here
            // the way they create it, first, so they only ever find it.
            await ExecuteAsync(connection, $"""
                DO $$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{ApplicationRole}') THEN
                        CREATE ROLE {ApplicationRole} LOGIN;
                    END IF;
                EXCEPTION WHEN duplicate_object OR unique_violation THEN
                    NULL;
                END $$;
                """);
            await ExecuteAsync(connection, $"""
                CREATE TABLE IF NOT EXISTS {TemplateRegistry} (
                    name text PRIMARY KEY,
                    key text NOT NULL,
                    last_used timestamptz NOT NULL
                )
                """);

            var abandoned = new List<string>();
            await using (var databases = new NpgsqlCommand("SELECT datname FROM pg_database", connection))
            await using (var reader = await databases.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var name = reader.GetString(0);
                    if (DatabaseOwner.IsOwnedByDeadProcess(name)) abandoned.Add(name);
                }
            }

            foreach (var name in abandoned)
                await ExecuteAsync(connection, $"""DROP DATABASE IF EXISTS "{name}" WITH (FORCE)""");

            var stale = new List<string>();
            await using (var templates = new NpgsqlCommand($"SELECT name FROM {TemplateRegistry} WHERE last_used < now() - @retention", connection))
            {
                templates.Parameters.AddWithValue("retention", TemplateRetention);
                await using var reader = await templates.ExecuteReaderAsync();
                while (await reader.ReadAsync()) stale.Add(reader.GetString(0));
            }

            foreach (var name in stale)
            {
                await DropTemplateAsync(connection, name);
                await using var forget = new NpgsqlCommand($"DELETE FROM {TemplateRegistry} WHERE name = @name", connection);
                forget.Parameters.AddWithValue("name", name);
                await forget.ExecuteNonQueryAsync();
            }
        }
        finally
        {
            await ExecuteAsync(connection, "SELECT pg_advisory_unlock(hashtextextended('geoassets-testing-prepare', 0))");
        }
    }

    internal async Task CreateNamedDatabaseAsync(string name, DatabaseTemplate? template, bool postgis, CancellationToken cancellationToken)
    {
        var source = template is null ? "" : $""" TEMPLATE "{await EnsureTemplateAsync(template, cancellationToken)}" """;
        await ExecuteAsync($"""CREATE DATABASE "{name}"{source}""", cancellationToken);
        if (postgis && template is null)
        {
            await using var connection = new NpgsqlConnection(ConnectionStringFor(name, pooling: false));
            await connection.OpenAsync(cancellationToken);
            await ExecuteAsync(connection, "CREATE EXTENSION IF NOT EXISTS postgis", cancellationToken);
        }
    }

    /// <summary>
    /// Builds a template under a lock every process honours: if no process built it yet, into a scratch database that is
    /// renamed only once the build succeeded, so a failed or interrupted build never leaves a half-built template behind.
    /// </summary>
    private async Task BuildTemplateAsync(DatabaseTemplate template)
    {
        var name = template.DatabaseName;
        var building = name + "_b";
        await using var connection = new NpgsqlConnection(AdminConnectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"SELECT pg_advisory_lock(hashtextextended('geoassets-testing-template:{name}', 0))");
        try
        {
            await using (var exists = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @name)", connection))
            {
                exists.Parameters.AddWithValue("name", name);
                if (await exists.ExecuteScalarAsync() is not true)
                {
                    await ExecuteAsync(connection, $"""DROP DATABASE IF EXISTS "{building}" WITH (FORCE)""");
                    await ExecuteAsync(connection, $"""CREATE DATABASE "{building}" """);
                    await template.Build(ConnectionStringFor(building, pooling: false));
                    await ExecuteAsync(connection, $"""SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{building}' AND pid <> pg_backend_pid()""");
                    await ExecuteAsync(connection, $"""ALTER DATABASE "{building}" RENAME TO "{name}" """);
                    await ExecuteAsync(connection, $"""ALTER DATABASE "{name}" WITH IS_TEMPLATE true ALLOW_CONNECTIONS false""");
                }
            }

            await using var used = new NpgsqlCommand(
                $"""
                INSERT INTO {TemplateRegistry} (name, key, last_used) VALUES (@name, @key, now())
                ON CONFLICT (name) DO UPDATE SET last_used = excluded.last_used
                """,
                connection);
            used.Parameters.AddWithValue("name", name);
            used.Parameters.AddWithValue("key", template.Key);
            await used.ExecuteNonQueryAsync();
        }
        finally
        {
            await ExecuteAsync(connection, $"SELECT pg_advisory_unlock(hashtextextended('geoassets-testing-template:{name}', 0))");
        }
    }

    private static async Task DropTemplateAsync(NpgsqlConnection connection, string name)
    {
        await using (var exists = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @name)", connection))
        {
            exists.Parameters.AddWithValue("name", name);
            if (await exists.ExecuteScalarAsync() is not true) return;
        }

        await ExecuteAsync(connection, $"""ALTER DATABASE "{name}" WITH IS_TEMPLATE false""");
        await ExecuteAsync(connection, $"""DROP DATABASE IF EXISTS "{name}" WITH (FORCE)""");
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken = default)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
