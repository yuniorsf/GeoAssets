using System.Runtime.ExceptionServices;
using Npgsql;

namespace GeoAssets.Testing.Postgres;

/// <summary>
/// What one test or class created on the shared PostGIS server (XD01-564): its databases (<see cref="CreateAsync"/>,
/// <see cref="CreateSetAsync"/>), the databases its code under test created by name (<see cref="TrackName"/>) and anything
/// else disposable it must outlive, such as a test host (<see cref="Track{T}"/>). Disposing it disposes all of them in the
/// reverse order they were tracked — so a host tracked after its database is stopped before the database is dropped —
/// clears the pools named by <see cref="ClearPoolsOf"/> before each drop, keeps going past a failure and rethrows the
/// failures at the end.
/// </summary>
public sealed class TrackedDatabases : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly List<Tracked> _tracked = [];
    private readonly List<string> _pools = [];
    private bool _disposed;

    /// <summary>Creates a database on <see cref="SharedPostgis.GetServerAsync"/>, dropped when this is disposed.</summary>
    public async Task<PostgisDatabase> CreateAsync(
        string prefix, DatabaseTemplate? template = null, bool postgis = false, CancellationToken cancellationToken = default)
    {
        var server = await SharedPostgis.GetServerAsync().ConfigureAwait(false);
        var database = await server.CreateDatabaseAsync(prefix, template, postgis, cancellationToken).ConfigureAwait(false);
        Add(new Tracked(database.DisposeAsync, Drops: true));
        return database;
    }

    /// <summary>Creates a set of databases on <see cref="SharedPostgis.GetServerAsync"/>, all dropped when this is disposed.</summary>
    public async Task<PostgisDatabaseSet> CreateSetAsync(IEnumerable<DatabaseRequest> requests, CancellationToken cancellationToken = default)
    {
        var server = await SharedPostgis.GetServerAsync().ConfigureAwait(false);
        var set = await server.CreateDatabaseSetAsync(requests, cancellationToken).ConfigureAwait(false);
        Add(new Tracked(set.DisposeAsync, Drops: true));
        return set;
    }

    /// <summary>Disposes <paramref name="resource"/> with the rest, before anything tracked earlier; returns it.</summary>
    public T Track<T>(T resource)
        where T : IAsyncDisposable
    {
        ArgumentNullException.ThrowIfNull(resource);
        Add(new Tracked(resource.DisposeAsync, Drops: false));
        return resource;
    }

    /// <summary>
    /// Drops the database <paramref name="databaseName"/> of the shared server — one the code under test created on
    /// <see cref="PostgisServer.NewDatabaseName"/> — with the rest; nothing to drop if it never was created.
    /// </summary>
    public void TrackName(string databaseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        Add(new Tracked(async () => await (await SharedPostgis.GetServerAsync().ConfigureAwait(false)).DropDatabaseAsync(databaseName).ConfigureAwait(false), Drops: true));
    }

    /// <summary>Also clears the pool of <paramref name="connectionString"/> (e.g. a role's) before the databases are dropped.</summary>
    public void ClearPoolsOf(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pools.Add(connectionString);
        }
    }

    /// <summary>Disposes everything tracked, last tracked first; a second call does nothing.</summary>
    public async ValueTask DisposeAsync()
    {
        Tracked[] tracked;
        string[] pools;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            tracked = [.. _tracked];
            pools = [.. _pools];
            _tracked.Clear();
            _pools.Clear();
        }

        var failures = new List<Exception>();
        for (var i = tracked.Length - 1; i >= 0; i--)
        {
            try
            {
                if (tracked[i].Drops) ClearPools(pools);
                await tracked[i].DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                failures.Add(failure);
            }
        }

        if (failures.Count == 1) ExceptionDispatchInfo.Throw(failures[0]);
        if (failures.Count > 1) throw new AggregateException("Disposing the tracked test resources failed.", failures);
    }

    private static void ClearPools(string[] pools)
    {
        foreach (var connectionString in pools)
        {
            using var connection = new NpgsqlConnection(connectionString);
            NpgsqlConnection.ClearPool(connection);
        }
    }

    private void Add(Tracked tracked)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _tracked.Add(tracked);
        }
    }

    private sealed record Tracked(Func<ValueTask> DisposeAsync, bool Drops);
}
