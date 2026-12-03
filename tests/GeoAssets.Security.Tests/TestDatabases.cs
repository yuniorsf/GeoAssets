using System.Collections.Concurrent;

namespace GeoAssets.Security.Tests;

/// <summary>
/// The databases one test makes (XD01-540): a test class holds one and calls <see cref="DropAllAsync"/> when the test is
/// done (<c>IAsyncLifetime.DisposeAsync</c> — xUnit v2 never disposes a test class asynchronously otherwise), which drops
/// every database it handed out — for a migration-chain test, whose contexts are disposed by shared contract bodies that
/// never see the database.
/// </summary>
internal sealed class TestDatabases
{
    private readonly ConcurrentStack<SecurityDatabase> _databases = new();

    /// <summary>A database nothing has created yet (<see cref="SecurityTestContainerFixture.NewDatabaseAsync"/>), dropped with the others.</summary>
    public async Task<SecurityDatabase> NewAsync(string prefix)
    {
        var database = await SecurityTestContainerFixture.NewDatabaseAsync(prefix);
        _databases.Push(database);
        return database;
    }

    /// <summary>Drops every database handed out so far.</summary>
    public async Task DropAllAsync()
    {
        while (_databases.TryPop(out var database))
            await database.DisposeAsync();
    }
}
