using Xunit;

namespace GeoAssets.Testing.Postgres;

/// <summary>
/// An xUnit fixture holding one database of its own on the test assembly's shared server (<see cref="SharedPostgis"/>): a copy of
/// <see cref="Template"/> (or an empty database), dropped when the fixture is disposed, with a Respawn
/// <see cref="ResetAsync"/> back to the state it was created in. Derive one per template and expose it as an
/// <c>ICollectionFixture&lt;T&gt;</c> of a collection (the classes of the collection share the database and run one after
/// another) or as an <c>IClassFixture&lt;T&gt;</c> (each class a database of its own, classes in parallel) — the container is
/// shared either way.
/// </summary>
public abstract class PostgisDatabaseFixture : IAsyncLifetime
{
    private PostgisServer? _server;
    private PostgisDatabase? _database;
    private DatabaseReset? _reset;

    /// <summary>The template the database is a copy of; <c>null</c> = an empty database.</summary>
    protected abstract DatabaseTemplate? Template { get; }

    /// <summary>The prefix of the database's name, after its owner.</summary>
    protected virtual string DatabasePrefix => GetType().Name;

    /// <summary>Tables (<c>schema.table</c>) <see cref="ResetAsync"/> keeps although they are empty when the database is created.</summary>
    protected virtual IEnumerable<string> TablesToKeep => [];

    /// <summary>The shared server.</summary>
    public PostgisServer Server => _server ?? throw NotInitialized();

    /// <summary>The fixture's database.</summary>
    public PostgisDatabase Database => _database ?? throw NotInitialized();

    /// <summary>The superuser's pooled connection string to the fixture's database.</summary>
    public string ConnectionString => Database.ConnectionString;

    /// <summary>The Respawn reset of the fixture's database, as created right after the database.</summary>
    public DatabaseReset Reset => _reset ?? throw NotInitialized();

    /// <summary>Empties what the tests wrote, keeping the schema, migration history and what the database was created with.</summary>
    public Task ResetAsync(CancellationToken cancellationToken = default) => Reset.ResetAsync(cancellationToken);

    public async Task InitializeAsync()
    {
        _server = await SharedPostgis.GetServerAsync();
        _database = await _server.CreateDatabaseAsync(DatabasePrefix, Template);
        await OnCreatedAsync(_database);
        _reset = await DatabaseReset.CreateAsync(_database.ConnectionString, TablesToKeep);
    }

    public async Task DisposeAsync()
    {
        if (_database is not null) await _database.DisposeAsync();
    }

    /// <summary>Runs once the database exists, before the reset takes its baseline — roles, grants, a fixture's own seed.</summary>
    protected virtual Task OnCreatedAsync(PostgisDatabase database) => Task.CompletedTask;

    private static InvalidOperationException NotInitialized() => new("The fixture is not initialized yet.");
}
