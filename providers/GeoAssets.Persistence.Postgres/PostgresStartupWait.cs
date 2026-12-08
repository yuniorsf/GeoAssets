using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace GeoAssets.Persistence.Postgres;

/// <summary>
/// Waits, at host startup, until PostgreSQL accepts a connection (XD01-624). After a Docker or host restart every container
/// starts at once and a host can be up seconds before its database: its first startup query then failed with
/// <em>connection refused</em> and the host crashed. Only a transient failure is retried — the server unreachable or its
/// name unresolved, a connection timeout, <c>57P03</c> <em>the database system is starting up</em>, or anything else Npgsql
/// reports as transient — with a doubling delay (0.5 s up to 5 s) until the deadline; then the last failure is thrown, as
/// before. A wrong password, a missing database or any other failure is thrown at once.
/// </summary>
public static partial class PostgresStartupWait
{
    /// <summary>How long a host waits for its database by default.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    internal static readonly TimeSpan InitialDelay = TimeSpan.FromMilliseconds(500);
    internal static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Opens (and closes) a connection with <paramref name="connectionString"/>, retrying a transient failure until
    /// <paramref name="timeout"/> has passed (<see cref="TimeSpan.Zero"/> = a single attempt). An attempt in progress at the
    /// deadline runs to its own connection timeout.
    /// </summary>
    public static Task WaitUntilReachableAsync(
        string connectionString, TimeSpan timeout, TimeProvider timeProvider, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return WaitAsync(ct => OpenAndCloseAsync(connectionString, ct), timeout, timeProvider, logger, cancellationToken);
    }

    internal static async Task WaitAsync(
        Func<CancellationToken, Task> probe, TimeSpan timeout, TimeProvider timeProvider, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);

        var started = timeProvider.GetTimestamp();
        var delay = InitialDelay;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await probe(cancellationToken).ConfigureAwait(false);
                if (attempt > 1)
                {
                    var elapsed = timeProvider.GetElapsedTime(started);
                    LogReachable(logger, attempt, elapsed);
                }

                return;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsTransient(exception))
            {
                var remaining = timeout - timeProvider.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero)
                    throw;

                var wait = delay < remaining ? delay : remaining;
                LogNotReachable(logger, attempt, exception.Message, wait, remaining);
                await Task.Delay(wait, timeProvider, cancellationToken).ConfigureAwait(false);
                delay = delay * 2 < MaxDelay ? delay * 2 : MaxDelay;
            }
        }
    }

    /// <summary>Whether <paramref name="exception"/>, or an exception it wraps, says the database may accept a connection later.</summary>
    internal static bool IsTransient(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case PostgresException postgres:
                    return postgres.IsTransient
                        || string.Equals(postgres.SqlState, PostgresErrorCodes.CannotConnectNow, StringComparison.Ordinal);
                case NpgsqlException { IsTransient: true }:
                case SocketException:
                case TimeoutException:
                    return true;
            }
        }

        return false;
    }

    private static async Task OpenAndCloseAsync(string connectionString, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(
        EventId = 6241,
        Level = LogLevel.Warning,
        Message = "PostgreSQL is not reachable yet (attempt {Attempt}: {Reason}); retrying in {Delay}, giving up in {Remaining}.")]
    private static partial void LogNotReachable(ILogger logger, int attempt, string reason, TimeSpan delay, TimeSpan remaining);

    [LoggerMessage(EventId = 6242, Level = LogLevel.Information, Message = "PostgreSQL is reachable after {Attempts} attempts ({Elapsed}).")]
    private static partial void LogReachable(ILogger logger, int attempts, TimeSpan elapsed);
}
