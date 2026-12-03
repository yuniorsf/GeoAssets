using Xunit;

namespace GeoAssets.Security.Tests;

/// <summary>
/// The database a test class makes on first use (<see cref="GetAsync"/>) and shares between its tests, dropped once the
/// class is done (XD01-540): the class declares <c>IClassFixture&lt;ClassDatabase&lt;TTests&gt;&gt;</c> and xUnit disposes
/// this fixture after the class's last test. No test constructor takes it, so it stays internal (CA1515).
/// </summary>
/// <typeparam name="TTests">The test class, so every class has a database of its own.</typeparam>
internal sealed class ClassDatabase<TTests> : IAsyncLifetime
    where TTests : class
{
    private static readonly SemaphoreSlim Lock = new(1, 1);
    private static SecurityDatabase? _database;

    /// <summary>The connection string of the class's database, which <paramref name="create"/> makes on the first call.</summary>
    public static async Task<string> GetAsync(Func<Task<SecurityDatabase>> create)
    {
        ArgumentNullException.ThrowIfNull(create);

        await Lock.WaitAsync();
        try
        {
            _database ??= await create();
            return _database.ConnectionString;
        }
        finally
        {
            Lock.Release();
        }
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await Lock.WaitAsync();
        try
        {
            if (_database is null) return;

            await _database.DisposeAsync();
            _database = null;
        }
        finally
        {
            Lock.Release();
        }
    }
}
