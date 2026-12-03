using DotNet.Testcontainers.Images;
using Testcontainers.PostgreSql;

namespace GeoAssets.Testing.Postgres;

/// <summary>
/// The one PostGIS server of a test assembly (XD01-525): a <see cref="Image"/> Testcontainer started on first use and shared
/// by every class of the assembly, each of which takes databases of its own on it (<see cref="PostgisServer"/>), so classes
/// stay isolated and parallel without a container each.
/// <para>
/// With <see cref="ReuseEnvironmentVariable"/> = <c>true</c> (<c>scripts/test-integration.sh</c>'s default; CI leaves it
/// unset) the container is started with <c>WithReuse(true)</c> and labelled with the checkout and configuration of the test
/// assembly's build output (<see cref="AssemblyPurpose"/>): every test project of the run, and the next run, find the same
/// container — one PostgreSQL instead of one per project — and the migrated template databases on it survive between runs,
/// while another worktree or configuration gets a container of its own. Otherwise the container is ephemeral and removed by
/// Ryuk with the test session, as before. Never a host volume, a fixed host port or a developer's container.
/// </para>
/// </summary>
public static class SharedPostgis
{
    /// <summary>The image of every Testcontainers PostgreSQL server in this repository — a superset of <c>postgres:16</c>.</summary>
    public const string Image = "postgis/postgis:16-3.5";

    /// <summary>
    /// The image's only platform: <see cref="Image"/> is published for <c>linux/amd64</c> alone, so an arm64 Docker host
    /// (Apple Silicon) must ask for it explicitly — it runs emulated there.
    /// </summary>
    public const string ImagePlatform = "linux/amd64";

    /// <summary><c>true</c> reuses the container across the test projects of a run and across runs.</summary>
    public const string ReuseEnvironmentVariable = "GEOASSETS_TESTCONTAINERS_REUSE";

    /// <summary>The superuser every container is started with.</summary>
    public const string Username = "geoassets";

    /// <summary>The superuser's password.</summary>
    public const string Password = "geoassets";

    /// <summary>The label naming what a container is for, so a reused one is found again and recognized as a test's.</summary>
    public const string PurposeLabel = "org.geoassets.testing.purpose";

    private static readonly SemaphoreSlim StartLock = new(1, 1);

    // Rooted for the life of the process; Ryuk (or, with reuse, nobody) removes the containers.
    private static readonly System.Collections.Concurrent.ConcurrentBag<PostgreSqlContainer> Containers = [];
    private static PostgisServer? _server;

    /// <summary>
    /// The <see cref="PurposeLabel"/> of this test assembly's server: <c>shared-</c> and a hash of the checkout and build
    /// configuration its output belongs to (<c>…/{Checkout}/tests/{Project}/bin/{Configuration}/…</c>).
    /// </summary>
    public static string AssemblyPurpose { get; } = PurposeOf(AppContext.BaseDirectory);

    /// <summary>Whether <see cref="ReuseEnvironmentVariable"/> asks for a reused container.</summary>
    public static bool ReuseEnabled =>
        string.Equals(Environment.GetEnvironmentVariable(ReuseEnvironmentVariable)?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The builder of every PostGIS Testcontainer: <see cref="Image"/>, the superuser, the <c>postgres</c> maintenance
    /// database, room for the connections of many parallel classes, <see cref="PurposeLabel"/> = <paramref name="purpose"/>
    /// and <c>WithReuse</c> per <see cref="ReuseEnabled"/>; <see cref="StartAsync"/> starts one.
    /// </summary>
    public static PostgreSqlBuilder CreateBuilder(string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        return new PostgreSqlBuilder(new DockerImage(Image, new Platform(ImagePlatform)))
            .WithDatabase(PostgisServer.MaintenanceDatabase)
            .WithUsername(Username)
            .WithPassword(Password)
            // Every class of every test project of a run may hold a pool on the one server.
            .WithCommand("-c", "max_connections=1000")
            .WithLabel(PurposeLabel, purpose)
            .WithReuse(ReuseEnabled);
    }

    /// <summary>The test assembly's server, started (or, with reuse, found) on first use.</summary>
    public static async Task<PostgisServer> GetServerAsync()
    {
        if (Volatile.Read(ref _server) is { } started) return started;

        await StartLock.WaitAsync();
        try
        {
            if (_server is not null) return _server;

            var server = await StartAsync(AssemblyPurpose);
            Volatile.Write(ref _server, server);
            return server;
        }
        finally
        {
            StartLock.Release();
        }
    }

    /// <summary>
    /// Starts a server of its own for <paramref name="purpose"/> from <see cref="CreateBuilder"/>, changed by
    /// <paramref name="customize"/> (e.g. a server setting a suite needs) — with reuse under a lock every test process of the
    /// machine honours, so two processes of one purpose find one container instead of each creating its own — and prepares it.
    /// </summary>
    public static async Task<PostgisServer> StartAsync(string purpose, Func<PostgreSqlBuilder, PostgreSqlBuilder>? customize = null)
    {
        var builder = CreateBuilder(purpose);
        var container = (customize is null ? builder : customize(builder)).Build();
        Containers.Add(container);
        if (ReuseEnabled)
        {
            await using (await CrossProcessLock.AcquireAsync($"geoassets-testing-postgis-{Hash(purpose)}.lock", TimeSpan.FromMinutes(5)))
                await container.StartAsync();
        }
        else
        {
            await container.StartAsync();
        }

        var server = new PostgisServer(container.GetConnectionString());
        await server.PrepareAsync();
        return server;
    }

    private static string PurposeOf(string baseDirectory)
    {
        // …/{Root}/tests/{Project}/bin/{Configuration}/{Framework}/: every test project of one checkout and configuration
        // shares the server; another worktree or configuration gets one of its own.
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));
        var parts = directory.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var bin = Array.LastIndexOf(parts, "bin");
        var scope = bin > 1
            ? string.Join('/', parts[..(bin - 1)]) + "|" + (bin + 1 < parts.Length ? parts[bin + 1] : "")
            : directory;
        return $"shared-{Hash(scope)}";
    }

    private static string Hash(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..12];
}
