using GeoAssets.Testing.Postgres;
using Npgsql;

namespace GeoAssets.Security.Tests;

/// <summary>
/// A database of this suite on the shared PostGIS server, owned by this process (XD01-540). Disposing it clears this
/// process's pools to it — the owner's and <see cref="SecurityTestContainerFixture.TenantScopedRole"/>'s — and drops it
/// (<c>DROP DATABASE … WITH (FORCE)</c>; nothing to drop when a migrator never created it). Dispose it only after every
/// host using it is stopped and disposed, or <c>FORCE</c> ends the host's sessions under it.
/// </summary>
internal sealed class SecurityDatabase : IAsyncDisposable
{
    private readonly PostgisServer _server;

    internal SecurityDatabase(PostgisServer server, string name)
    {
        _server = server;
        Name = name;
        ConnectionString = server.ConnectionStringFor(name);
    }

    /// <summary>The database's name on the server.</summary>
    public string Name { get; }

    /// <summary>The superuser's pooled connection string to the database.</summary>
    public string ConnectionString { get; }

    public async ValueTask DisposeAsync()
    {
        using (var scopedRole = new NpgsqlConnection(SecurityTestContainerFixture.AsScopedRole(ConnectionString)))
            NpgsqlConnection.ClearPool(scopedRole);

        await _server.DropDatabaseAsync(Name);
    }
}
