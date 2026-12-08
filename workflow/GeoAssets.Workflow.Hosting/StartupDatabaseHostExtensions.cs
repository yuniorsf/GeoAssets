using System.Globalization;
using GeoAssets.Persistence.Postgres;

namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// Waits for the host's PostgreSQL database before its first startup query (XD01-624), so a host started before its
/// database — every container at once after a Docker or host restart — starts once the database accepts connections
/// instead of crashing. See <see cref="PostgresStartupWait"/>.
/// </summary>
public static class StartupDatabaseHostExtensions
{
    /// <summary>
    /// How long to wait (a <see cref="TimeSpan"/>, e.g. <c>00:01:00</c>; default <see cref="PostgresStartupWait.DefaultTimeout"/>;
    /// <c>00:00:00</c> = a single attempt, as before). Environment variable <c>Database__StartupWaitTimeout</c>.
    /// </summary>
    public const string TimeoutKey = "Database:StartupWaitTimeout";

    /// <summary>Waits until <paramref name="connectionString"/>'s database accepts a connection, or the timeout passes.</summary>
    public static Task WaitForPostgresAsync(this WebApplication app, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(app);

        return PostgresStartupWait.WaitUntilReachableAsync(
            connectionString,
            StartupWaitTimeout(app.Configuration),
            app.Services.GetService<TimeProvider>() ?? TimeProvider.System,
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PostgresStartupWait).FullName!),
            app.Lifetime.ApplicationStopping);
    }

    internal static TimeSpan StartupWaitTimeout(IConfiguration configuration)
    {
        var value = configuration[TimeoutKey];
        if (string.IsNullOrWhiteSpace(value))
            return PostgresStartupWait.DefaultTimeout;

        return TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var timeout) && timeout >= TimeSpan.Zero
            ? timeout
            : throw new InvalidOperationException(
                $"{TimeoutKey} is '{value}': it must be a non-negative TimeSpan such as 00:01:00 (00:00:00 = do not wait).");
    }
}
