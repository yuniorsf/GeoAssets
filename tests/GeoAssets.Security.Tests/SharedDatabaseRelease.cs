using Xunit;

namespace GeoAssets.Security.Tests;

/// <summary>
/// Drops <see cref="SecurityTestContainerFixture.EnsureStartedAsync"/>'s shared database once a class of
/// <see cref="SecurityTestContainerFixture.SharedDatabaseCollection"/> is done (XD01-540): each of those classes declares
/// <c>IClassFixture&lt;SharedDatabaseRelease&gt;</c>, and the collection runs them one after another, so the next class
/// starts on a fresh copy and the last leaves none behind. No test constructor takes it, so it stays internal (CA1515).
/// </summary>
internal sealed class SharedDatabaseRelease : IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => SecurityTestContainerFixture.ReleaseSharedDatabaseAsync();
}
