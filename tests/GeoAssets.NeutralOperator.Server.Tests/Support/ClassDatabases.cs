using GeoAssets.Testing.Postgres;
using Xunit;

namespace GeoAssets.NeutralOperator.Server.Tests.Support;

/// <summary>
/// The databases a test class makes for all of its tests (<see cref="Databases"/>), dropped once the class is done
/// (XD01-564): the class declares <c>IClassFixture&lt;ClassDatabases&lt;TTests&gt;&gt;</c> and xUnit disposes this fixture
/// after the class's last test. No test constructor takes it, so it stays internal (CA1515).
/// </summary>
/// <typeparam name="TTests">The test class, so every class has databases of its own.</typeparam>
internal sealed class ClassDatabases<TTests> : IAsyncLifetime
    where TTests : class
{
    private static TrackedDatabases _databases = new();

    /// <summary>Where the class's tests create their shared databases.</summary>
    public static TrackedDatabases Databases => Volatile.Read(ref _databases);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await Interlocked.Exchange(ref _databases, new TrackedDatabases()).DisposeAsync();
}
