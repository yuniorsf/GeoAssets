using System.Net.Sockets;
using FluentAssertions;
using GeoAssets.Persistence.Postgres;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Xunit;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>XD01-624: a host waits for its database at startup, retrying only what can clear up on its own.</summary>
public sealed class PostgresStartupWaitTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static TheoryData<Exception, bool> Failures() => new()
    {
        { new NpgsqlException("Failed to connect to 172.22.0.12:5432", new SocketException((int)SocketError.ConnectionRefused)), true },
        { new NpgsqlException("No such host is known", new SocketException((int)SocketError.HostNotFound)), true },
        { new NpgsqlException("Exception while connecting", new TimeoutException()), true },
        { Postgres(PostgresErrorCodes.CannotConnectNow, "the database system is starting up"), true },
        { new SocketException((int)SocketError.ConnectionRefused), true },
        { new InvalidOperationException("An exception has been raised", Postgres(PostgresErrorCodes.CannotConnectNow, "starting up")), true },
        { Postgres(PostgresErrorCodes.InvalidPassword, "password authentication failed for user \"postgres\""), false },
        { Postgres(PostgresErrorCodes.InvalidCatalogName, "database \"geoassets_x\" does not exist"), false },
        { Postgres(PostgresErrorCodes.UndefinedColumn, "column \"geom_3857\" does not exist"), false },
        { new InvalidOperationException("Connection string 'GeoAssets' not found."), false },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void IsTransient_RetriesOnlyWhatTheDatabaseCanClearUpOnItsOwn(Exception failure, bool transient)
    {
        ArgumentNullException.ThrowIfNull(failure);

        PostgresStartupWait.IsTransient(failure).Should().Be(transient);
    }

    [Fact]
    public async Task ADatabaseThatComesUpWithinTheDeadline_IsWaitedFor()
    {
        var time = new FakeTimeProvider();
        var logger = new CountingLogger();
        var attempts = 0;
        Task Probe(CancellationToken _) => ++attempts < 4 ? Task.FromException(Refused()) : Task.CompletedTask;

        var wait = PostgresStartupWait.WaitAsync(Probe, Timeout, time, logger, CancellationToken.None);
        await Drive(wait, time);

        await wait;
        attempts.Should().Be(4);
        time.GetUtcNow().Should().Be(new FakeTimeProvider().GetUtcNow() + TimeSpan.FromSeconds(0.5 + 1 + 2), "the delay doubles from 0.5 s");
        logger.Warnings.Should().Be(3);
        logger.Informations.Should().Be(1, "the host says when the database answered");
    }

    [Fact]
    public async Task ADatabaseThatIsUpAtOnce_IsNotWaitedFor()
    {
        var time = new FakeTimeProvider();
        var logger = new CountingLogger();

        await PostgresStartupWait.WaitAsync(_ => Task.CompletedTask, Timeout, time, logger, CancellationToken.None);

        logger.Warnings.Should().Be(0);
        logger.Informations.Should().Be(0);
    }

    [Fact]
    public async Task ADatabaseStillUnreachableAtTheDeadline_FailsWithTheLastFailure()
    {
        var time = new FakeTimeProvider();
        var start = time.GetUtcNow();
        var attempts = 0;
        Exception? last = null;
        Task Probe(CancellationToken _)
        {
            attempts++;
            last = Refused();
            return Task.FromException(last);
        }

        var wait = PostgresStartupWait.WaitAsync(Probe, Timeout, time, NullLogger.Instance, CancellationToken.None);
        await Drive(wait, time);

        var thrown = await FluentActions.Awaiting(() => wait).Should().ThrowAsync<NpgsqlException>();
        thrown.Which.Should().BeSameAs(last);
        (time.GetUtcNow() - start).Should().Be(Timeout, "the last delay is cut to the time left, then one more attempt");
        attempts.Should().Be(6, "0.5 + 1 + 2 + 4 + 2.5 s of delays, an attempt before and after each");
    }

    [Fact]
    public async Task ADelayNeverExceedsFiveSeconds()
    {
        var time = new FakeTimeProvider();
        var start = time.GetUtcNow();
        var attempts = new List<TimeSpan>();
        Task Probe(CancellationToken _)
        {
            attempts.Add(time.GetUtcNow() - start);
            return attempts.Count < 7 ? Task.FromException(Refused()) : Task.CompletedTask;
        }

        var wait = PostgresStartupWait.WaitAsync(Probe, TimeSpan.FromMinutes(1), time, NullLogger.Instance, CancellationToken.None);
        await Drive(wait, time);
        await wait;

        attempts.Zip(attempts.Skip(1), (a, b) => b - a).Should().Equal(
            TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(PostgresErrorCodes.InvalidPassword)]
    [InlineData(PostgresErrorCodes.InvalidCatalogName)]
    public async Task ANonTransientFailure_FailsAtOnce(string sqlState)
    {
        var time = new FakeTimeProvider();
        var start = time.GetUtcNow();
        var attempts = 0;
        Task Probe(CancellationToken _)
        {
            attempts++;
            return Task.FromException(Postgres(sqlState, "refused"));
        }

        var thrown = await FluentActions.Awaiting(() => PostgresStartupWait.WaitAsync(Probe, Timeout, time, NullLogger.Instance, CancellationToken.None))
            .Should().ThrowAsync<PostgresException>();

        thrown.Which.SqlState.Should().Be(sqlState);
        attempts.Should().Be(1);
        time.GetUtcNow().Should().Be(start);
    }

    [Fact]
    public async Task AZeroTimeout_MakesASingleAttempt()
    {
        var attempts = 0;
        Task Probe(CancellationToken _)
        {
            attempts++;
            return Task.FromException(Refused());
        }

        await FluentActions.Awaiting(() => PostgresStartupWait.WaitAsync(Probe, TimeSpan.Zero, new FakeTimeProvider(), NullLogger.Instance, CancellationToken.None))
            .Should().ThrowAsync<NpgsqlException>();

        attempts.Should().Be(1);
    }

    [Fact]
    public async Task Cancellation_StopsTheWait()
    {
        var time = new FakeTimeProvider();
        using var stopping = new CancellationTokenSource();

        var wait = PostgresStartupWait.WaitAsync(_ => Task.FromException(Refused()), Timeout, time, NullLogger.Instance, stopping.Token);
        await stopping.CancelAsync();

        await FluentActions.Awaiting(() => wait).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public Task ANegativeTimeout_IsRefused() =>
        FluentActions.Awaiting(() => PostgresStartupWait.WaitAsync(_ => Task.CompletedTask, TimeSpan.FromSeconds(-1), TimeProvider.System, NullLogger.Instance, CancellationToken.None))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();

    [Fact]
    public async Task ARealConnectionRefused_IsTransient_AndRethrownAtTheDeadline()
    {
        // Port 1 on loopback: nothing listens, so Npgsql fails the way the silo did on 2026-12-07.
        const string unreachable = "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=2;Pooling=false";

        var thrown = await FluentActions.Awaiting(() => PostgresStartupWait.WaitUntilReachableAsync(unreachable, TimeSpan.Zero, TimeProvider.System, NullLogger.Instance, CancellationToken.None))
            .Should().ThrowAsync<NpgsqlException>();

        PostgresStartupWait.IsTransient(thrown.Which).Should().BeTrue();
    }

    private static async Task Drive(Task wait, FakeTimeProvider time)
    {
        for (var step = 0; step < 1_000 && !wait.IsCompleted; step++)
        {
            time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Yield();
        }
    }

    private static NpgsqlException Refused() =>
        new("Failed to connect to 172.22.0.12:5432", new SocketException((int)SocketError.ConnectionRefused));

    private static PostgresException Postgres(string sqlState, string message) => new(message, "FATAL", "FATAL", sqlState);

    private sealed class CountingLogger : ILogger
    {
        public int Warnings { get; private set; }

        public int Informations { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Warnings++;
            else if (logLevel == LogLevel.Information)
                Informations++;
        }
    }
}
