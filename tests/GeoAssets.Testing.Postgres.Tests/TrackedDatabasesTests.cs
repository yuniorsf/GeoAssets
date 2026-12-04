using FluentAssertions;
using Npgsql;
using Xunit;

namespace GeoAssets.Testing.Postgres.Tests;

/// <summary>
/// <see cref="TrackedDatabases"/> (XD01-564): what a test or class tracked is disposed last first — a host before the database
/// it uses — past failures, once; databases created by name are dropped by name; the extra pools are cleared before the drops.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Postgres")]
public sealed class TrackedDatabasesTests
{
    [Fact]
    public async Task DisposeAsync_DisposesWhatWasTrackedLastFirst_SoAHostStopsWhileItsDatabaseStillExists()
    {
        var server = await SharedPostgis.GetServerAsync();
        var order = new List<string>();
        var tracked = new TrackedDatabases();
        var database = await tracked.CreateAsync("tracked_lifo");
        bool? existedWhenTheHostStopped = null;
        tracked.Track(new Probe(() => order.Add("first")));
        tracked.Track(new Probe(async () =>
        {
            existedWhenTheHostStopped = await ExistsAsync(server, database.Name);
            order.Add("host");
        }));
        tracked.Track(new Probe(() => order.Add("last")));

        await tracked.DisposeAsync();

        order.Should().Equal("last", "host", "first");
        existedWhenTheHostStopped.Should().BeTrue("the host was tracked after its database, so it is stopped before the drop");
        (await ExistsAsync(server, database.Name)).Should().BeFalse();
    }

    [Fact]
    public async Task DisposeAsync_KeepsGoingPastFailures_AndRethrowsThemAllAtTheEnd()
    {
        var server = await SharedPostgis.GetServerAsync();
        var tracked = new TrackedDatabases();
        var database = await tracked.CreateAsync("tracked_failures");
        var disposed = 0;
        tracked.Track(new Probe(() => throw new InvalidOperationException("first")));
        tracked.Track(new Probe(() => disposed++));
        tracked.Track(new Probe(() => throw new TimeoutException("last")));

        var act = async () => await tracked.DisposeAsync();

        var thrown = (await act.Should().ThrowAsync<AggregateException>()).Which;
        thrown.InnerExceptions.Select(e => e.Message).Should().Equal("last", "first");
        disposed.Should().Be(1);
        (await ExistsAsync(server, database.Name)).Should().BeFalse("a failure before the drop does not keep the database");
    }

    [Fact]
    public async Task DisposeAsync_WithOneFailure_RethrowsThatException()
    {
        var tracked = new TrackedDatabases();
        tracked.Track(new Probe(() => throw new InvalidOperationException("only")));

        var act = async () => await tracked.DisposeAsync();

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("only");
    }

    [Fact]
    public async Task DisposeAsync_IsIdempotent_AndNothingCanBeTrackedAfterIt()
    {
        var tracked = new TrackedDatabases();
        var disposed = 0;
        tracked.Track(new Probe(() => disposed++));

        await tracked.DisposeAsync();
        await tracked.DisposeAsync();

        disposed.Should().Be(1);
        var act = () => tracked.Track(new Probe(() => { }));
        act.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public async Task TrackName_DropsADatabaseCreatedByName_AndANameNeverCreatedIsNoFailure()
    {
        var server = await SharedPostgis.GetServerAsync();
        var created = PostgisServer.NewDatabaseName("tracked_by_name");
        var tracked = new TrackedDatabases();
        tracked.TrackName(created);
        tracked.TrackName(PostgisServer.NewDatabaseName("tracked_never_created"));
        await server.ExecuteAsync($"""CREATE DATABASE "{created}" """);

        await tracked.DisposeAsync();

        (await ExistsAsync(server, created)).Should().BeFalse();
    }

    [Fact]
    public async Task ClearPoolsOf_ClosesThatPoolsIdleSessions_BeforeTheDrops()
    {
        var server = await SharedPostgis.GetServerAsync();
        var tracked = new TrackedDatabases();
        var database = await tracked.CreateAsync("tracked_pools");
        var application = $"tracked-pool-{Guid.NewGuid():N}";
        var pooled = new NpgsqlConnectionStringBuilder(database.ConnectionString) { ApplicationName = application }.ConnectionString;
        await using (var connection = new NpgsqlConnection(pooled))
            await connection.OpenAsync();
        (await SessionsAsync(server, application)).Should().Be(1, "the closed connection stays open in its pool");
        tracked.ClearPoolsOf(pooled);
        long? sessionsBeforeTheDatabaseWasDropped = null;
        tracked.Track(new Probe(async () => sessionsBeforeTheDatabaseWasDropped = await SessionsWhenSettledAsync(server, application)));
        tracked.TrackName(PostgisServer.NewDatabaseName("tracked_never_created"));

        await tracked.DisposeAsync();

        sessionsBeforeTheDatabaseWasDropped.Should().Be(0, "the pool was cleared before the first drop");
        (await ExistsAsync(server, database.Name)).Should().BeFalse();
    }

    private static async Task<bool> ExistsAsync(PostgisServer server, string database) =>
        await ScalarAsync(server, new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @value)"), database) is true;

    private static async Task<long> SessionsAsync(PostgisServer server, string application) =>
        (long)(await ScalarAsync(server, new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE application_name = @value"), application))!;

    /// <summary>The sessions of <paramref name="application"/> once a closed one's backend had time to exit.</summary>
    private static async Task<long> SessionsWhenSettledAsync(PostgisServer server, string application)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var sessions = await SessionsAsync(server, application);
        while (sessions > 0 && !timeout.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), CancellationToken.None);
            sessions = await SessionsAsync(server, application);
        }

        return sessions;
    }

    private static async Task<object?> ScalarAsync(PostgisServer server, NpgsqlCommand command, string value)
    {
        await using var connection = new NpgsqlConnection(server.AdminConnectionString);
        await connection.OpenAsync();
        await using (command)
        {
            command.Connection = connection;
            command.Parameters.AddWithValue("value", value);
            return await command.ExecuteScalarAsync();
        }
    }

    private sealed class Probe(Func<Task> dispose) : IAsyncDisposable
    {
        public Probe(Action dispose)
            : this(() =>
            {
                dispose();
                return Task.CompletedTask;
            })
        {
        }

        public async ValueTask DisposeAsync() => await dispose();
    }
}
