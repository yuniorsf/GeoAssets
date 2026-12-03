namespace GeoAssets.Testing.Postgres;

/// <summary>A database of the tests on a <see cref="PostgisServer"/>, owned by this process; disposing it drops it.</summary>
public sealed class PostgisDatabase : IAsyncDisposable
{
    private readonly PostgisServer _server;

    internal PostgisDatabase(PostgisServer server, string name)
    {
        _server = server;
        Name = name;
        ConnectionString = server.ConnectionStringFor(name);
        UnpooledConnectionString = server.ConnectionStringFor(name, pooling: false);
    }

    /// <summary>The database's name on the server.</summary>
    public string Name { get; }

    /// <summary>The superuser's pooled connection string to the database.</summary>
    public string ConnectionString { get; }

    /// <summary>The superuser's unpooled connection string to the database.</summary>
    public string UnpooledConnectionString { get; }

    /// <summary>Drops the database, closing its sessions.</summary>
    public async ValueTask DisposeAsync() => await _server.DropDatabaseAsync(Name);
}
