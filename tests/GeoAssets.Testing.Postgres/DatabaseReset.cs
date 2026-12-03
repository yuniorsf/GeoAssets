using System.Text;
using Npgsql;
using Respawn;
using Respawn.Graph;

namespace GeoAssets.Testing.Postgres;

/// <summary>
/// Empties a test database between tests with Respawn (<see cref="DbAdapter.Postgres"/>: one <c>TRUNCATE … CASCADE</c> of
/// the tables in every user schema) while keeping what a test must not lose: the schema itself, row-level security, every
/// schema's EF Core migration history (<c>__EFMigrationsHistory*</c>), PostGIS's <c>spatial_ref_sys</c>, and every table that
/// already holds rows when the reset is created — the reference rows migrations seed (permissions, roles, seeded thematic
/// layers, …) or a fixture's own baseline. Create it on a pristine database, before any test writes.
/// <para>
/// A kept table is left alone entirely, so a row a test adds to one survives the reset; a kept table must not reference a
/// table that is emptied (<c>CASCADE</c> would empty it too) — a seeded table's references are seeded, hence kept, too.
/// It connects as the database's owner, which row-level security does not restrict and <c>TRUNCATE</c> ignores anyway.
/// </para>
/// </summary>
public sealed class DatabaseReset
{
    private readonly string _connectionString;
    private readonly Respawner _respawner;

    private DatabaseReset(string connectionString, Respawner respawner, IReadOnlyList<string> keptTables, IReadOnlyList<string> emptiedTables)
    {
        _connectionString = connectionString;
        _respawner = respawner;
        KeptTables = keptTables;
        EmptiedTables = emptiedTables;
    }

    /// <summary>The tables a reset leaves alone, as <c>schema.table</c>.</summary>
    public IReadOnlyList<string> KeptTables { get; }

    /// <summary>The tables a reset empties, as <c>schema.table</c>.</summary>
    public IReadOnlyList<string> EmptiedTables { get; }

    /// <summary>
    /// Inspects <paramref name="connectionString"/>'s database as it is now; <paramref name="keepTables"/> (<c>schema.table</c>)
    /// are kept too even while empty.
    /// </summary>
    public static async Task<DatabaseReset> CreateAsync(
        string connectionString, IEnumerable<string>? keepTables = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        var tables = await TablesAsync(connection, cancellationToken);
        var explicitlyKept = new HashSet<string>(keepTables ?? [], StringComparer.Ordinal);
        var populated = await PopulatedAsync(connection, tables, cancellationToken);
        var kept = tables
            .Where(t => t.Name.StartsWith("__EFMigrationsHistory", StringComparison.Ordinal)
                || string.Equals(t.Name, "spatial_ref_sys", StringComparison.Ordinal)
                || explicitlyKept.Contains(t.Qualified)
                || populated.Contains(t.Qualified))
            .ToList();

        var respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
        {
            DbAdapter = DbAdapter.Postgres,
            TablesToIgnore = [.. kept.Select(t => new Table(t.Schema, t.Name))],
        });

        return new DatabaseReset(
            connectionString,
            respawner,
            [.. kept.Select(t => t.Qualified).Order(StringComparer.Ordinal)],
            [.. tables.Except(kept).Select(t => t.Qualified).Order(StringComparer.Ordinal)]);
    }

    /// <summary>Empties every table that is not kept.</summary>
    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await _respawner.ResetAsync(connection);
    }

    private static async Task<List<UserTable>> TablesAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT table_schema, table_name FROM information_schema.tables
            WHERE table_type = 'BASE TABLE' AND table_schema <> 'information_schema' AND table_schema NOT LIKE 'pg\_%'
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var tables = new List<UserTable>();
        while (await reader.ReadAsync(cancellationToken)) tables.Add(new UserTable(reader.GetString(0), reader.GetString(1)));
        return tables;
    }

    private static async Task<HashSet<string>> PopulatedAsync(NpgsqlConnection connection, List<UserTable> tables, CancellationToken cancellationToken)
    {
        var populated = new HashSet<string>(StringComparer.Ordinal);
        if (tables.Count == 0) return populated;

        var sql = new StringBuilder();
        for (var i = 0; i < tables.Count; i++)
        {
            if (i > 0) sql.Append(" UNION ALL ");
            sql.Append("SELECT ").Append(i).Append(" WHERE EXISTS (SELECT 1 FROM ").Append(tables[i].Quoted).Append(')');
        }

        await using var command = new NpgsqlCommand(sql.ToString(), connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) populated.Add(tables[reader.GetInt32(0)].Qualified);
        return populated;
    }

    private sealed record UserTable(string Schema, string Name)
    {
        public string Qualified => $"{Schema}.{Name}";

        public string Quoted => $"\"{Schema.Replace("\"", "\"\"", StringComparison.Ordinal)}\".\"{Name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}
