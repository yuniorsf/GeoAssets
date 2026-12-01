using System.Collections.Concurrent;
using Npgsql;

namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// The <see cref="IFeatureWriteFeed"/> of the GeoAssets database (XD01-508): one dedicated, unpooled connection on
/// <c>LISTEN</c> <see cref="FeatureWriteNotifications.Channel"/>, with a keepalive (<see cref="KeepAliveSeconds"/>) so a
/// dead connection is noticed while waiting; each payload is decoded by <see cref="FeatureWriteNotifications.Decode"/>.
/// The announcements are sent by <see cref="FeatureWriteAnnouncer"/> inside the writes' transactions, so only committed
/// writes are heard, after their commit. Thread-safe: each <see cref="ListenAsync"/> opens a connection of its own.
/// </summary>
public sealed class PostgresFeatureWriteFeed : IFeatureWriteFeed
{
    /// <summary>Seconds of silence after which the listening connection is probed.</summary>
    public const int KeepAliveSeconds = 10;

    private const string ListenSql = "LISTEN " + FeatureWriteNotifications.Channel;

    private readonly string _listenConnectionString;

    /// <param name="connectionString">The GeoAssets database's.</param>
    public PostgresFeatureWriteFeed(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        _listenConnectionString = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = false,
            KeepAlive = KeepAliveSeconds,
        }.ConnectionString;
    }

    /// <inheritdoc />
    public async Task ListenAsync(
        Func<CancellationToken, Task> subscribed, Func<FeatureWriteAnnouncement, CancellationToken, Task> written, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(subscribed);
        ArgumentNullException.ThrowIfNull(written);

        var received = new ConcurrentQueue<string>();
        var connection = new NpgsqlConnection(_listenConnectionString);
        await using (connection.ConfigureAwait(false))
        {
            connection.Notification += (_, e) =>
            {
                if (string.Equals(e.Channel, FeatureWriteNotifications.Channel, StringComparison.Ordinal)) received.Enqueue(e.Payload);
            };

            await connection.OpenAsync(ct).ConfigureAwait(false);
            var listen = new NpgsqlCommand(ListenSql, connection);
            await using (listen.ConfigureAwait(false))
            {
                await listen.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await subscribed(ct).ConfigureAwait(false);
            while (true)
            {
                while (received.TryDequeue(out var payload))
                    await written(FeatureWriteNotifications.Decode(payload), ct).ConfigureAwait(false);

                await connection.WaitAsync(ct).ConfigureAwait(false);
            }
        }
    }
}
