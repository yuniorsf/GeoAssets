namespace GeoAssets.Testing.Postgres;

/// <summary>
/// Databases created together on one server (<see cref="PostgisServer.CreateDatabaseSetAsync"/>), addressed by their logical
/// names; disposing the set drops them all.
/// </summary>
public sealed class PostgisDatabaseSet : IAsyncDisposable
{
    private readonly Dictionary<string, PostgisDatabase> _databases;

    internal PostgisDatabaseSet(IEnumerable<(string LogicalName, PostgisDatabase Database)> databases) =>
        _databases = databases.ToDictionary(d => d.LogicalName, d => d.Database, StringComparer.Ordinal);

    /// <summary>The logical names of the set's databases.</summary>
    public IReadOnlyCollection<string> LogicalNames => _databases.Keys;

    /// <summary>The database created for <paramref name="logicalName"/>.</summary>
    public PostgisDatabase this[string logicalName] =>
        _databases.TryGetValue(logicalName, out var database)
            ? database
            : throw new KeyNotFoundException($"The set holds no database '{logicalName}' (it holds {string.Join(", ", _databases.Keys)}).");

    /// <summary>The superuser's pooled connection string to the database created for <paramref name="logicalName"/>.</summary>
    public string ConnectionString(string logicalName) => this[logicalName].ConnectionString;

    /// <summary>Drops every database of the set.</summary>
    public async ValueTask DisposeAsync()
    {
        foreach (var database in _databases.Values) await database.DisposeAsync();
    }
}
