namespace GeoAssets.Testing.Postgres;

/// <summary>
/// Databases a whole test process shares — a suite's static cache that every class reads (XD01-564). xUnit 2 has no
/// assembly fixture, so the suite declares <see cref="ProcessDatabasesTestFramework"/>, which drops them when the assembly's
/// last test has finished; the process-exit handler (<see cref="AppDomain.ProcessExit"/>) is only a fallback, as vstest kills
/// the test host shortly after the run (a process that dies first leaves them to the next <see cref="SharedPostgis"/> start
/// on a reused server, which drops the databases of dead processes). A host the cache
/// keeps on one of them is handed to <see cref="DisposeAtExit{T}"/>, so it is stopped before the drops. A database of a class
/// or a test belongs in a <see cref="TrackedDatabases"/> instead.
/// </summary>
public static class ProcessDatabases
{
    private static readonly Lock Gate = new();
    private static readonly List<(PostgisServer Server, string Name)> Databases = [];
    private static readonly List<IDisposable> Resources = [];
    private static int _exitHandlerRegistrations;

    /// <summary>How many times the process-exit handler was registered: once, by the first <see cref="CreateAsync"/> or <see cref="DisposeAtExit{T}"/>.</summary>
    internal static int ExitHandlerRegistrations => Volatile.Read(ref _exitHandlerRegistrations);

    /// <summary>The databases still to be dropped when the process exits.</summary>
    internal static IReadOnlyList<string> PendingNames
    {
        get
        {
            lock (Gate) return [.. Databases.Select(d => d.Name)];
        }
    }

    /// <summary>
    /// Creates a database on <see cref="SharedPostgis.GetServerAsync"/> that lives until the test process exits, then is
    /// dropped. Thread-safe.
    /// </summary>
    public static async Task<PostgisDatabase> CreateAsync(
        string prefix, DatabaseTemplate? template = null, bool postgis = false, CancellationToken cancellationToken = default)
    {
        var server = await SharedPostgis.GetServerAsync().ConfigureAwait(false);
        var database = await server.CreateDatabaseAsync(prefix, template, postgis, cancellationToken).ConfigureAwait(false);
        lock (Gate)
        {
            EnsureExitHandler();
            Databases.Add((server, database.Name));
        }

        return database;
    }

    /// <summary>
    /// Disposes <paramref name="resource"/> — e.g. a host a static cache keeps on a database of <see cref="CreateAsync"/> —
    /// when the process exits, before any database is dropped (last handed over, first disposed); returns it.
    /// </summary>
    public static T DisposeAtExit<T>(T resource)
        where T : IDisposable
    {
        ArgumentNullException.ThrowIfNull(resource);
        lock (Gate)
        {
            EnsureExitHandler();
            Resources.Add(resource);
        }

        return resource;
    }

    /// <summary>
    /// What the process-exit handler does: disposes the resources of <see cref="DisposeAtExit{T}"/>, then clears each
    /// database's pools and drops it, ignoring every failure — it must never throw while the process exits.
    /// </summary>
    internal static void DropAllNow()
    {
        IDisposable[] resources;
        (PostgisServer Server, string Name)[] databases;
        lock (Gate)
        {
            resources = [.. Resources];
            databases = [.. Databases];
            Resources.Clear();
            Databases.Clear();
        }

        for (var i = resources.Length - 1; i >= 0; i--)
        {
            try
            {
                resources[i].Dispose();
            }
            catch (Exception)
            {
                // Best effort at exit: the drop below ends whatever sessions the resource still holds.
            }
        }

        foreach (var (server, name) in databases)
        {
            try
            {
                server.DropDatabase(name);
            }
            catch (Exception)
            {
                // Best effort at exit: an unreachable server leaves the database to the next start's dead-process sweep.
            }
        }
    }

    private static void EnsureExitHandler()
    {
        if (_exitHandlerRegistrations != 0) return;

        AppDomain.CurrentDomain.ProcessExit += (_, _) => DropAllNow();
        Volatile.Write(ref _exitHandlerRegistrations, 1);
    }
}
