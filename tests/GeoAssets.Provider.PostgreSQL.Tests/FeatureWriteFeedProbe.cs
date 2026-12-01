using System.Threading.Channels;
using GeoAssets.Provider.PostgreSQL.Repositories;
using Npgsql;

namespace GeoAssets.Provider.PostgreSQL.Tests;

/// <summary>
/// Listens on <see cref="FeatureWriteNotifications.Channel"/> through the production <see cref="PostgresFeatureWriteFeed"/>
/// (XD01-508) and keeps every announcement heard, in delivery order. <see cref="HeardBeforeSentinelAsync"/> proves a
/// negative without sleeping: PostgreSQL delivers notifications in commit order, so everything committed before a sentinel
/// notification is heard before it.
/// </summary>
internal sealed class FeatureWriteFeedProbe : IAsyncDisposable
{
    /// <summary>The most an announcement may take to be heard.</summary>
    public static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    private readonly string _connectionString;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<FeatureWriteAnnouncement> _heard = Channel.CreateUnbounded<FeatureWriteAnnouncement>();
    private readonly TaskCompletionSource _subscribed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _listening = Task.CompletedTask;

    private FeatureWriteFeedProbe(string connectionString) => _connectionString = connectionString;

    /// <summary>A probe whose subscription is in place: every announcement committed from now on is heard.</summary>
    public static async Task<FeatureWriteFeedProbe> StartAsync(string connectionString)
    {
        var probe = new FeatureWriteFeedProbe(connectionString);
        probe._listening = new PostgresFeatureWriteFeed(connectionString).ListenAsync(
            _ =>
            {
                probe._subscribed.TrySetResult();
                return Task.CompletedTask;
            },
            (announcement, ct) => probe._heard.Writer.WriteAsync(announcement, ct).AsTask(),
            probe._stop.Token);

        var first = await Task.WhenAny(probe._subscribed.Task, probe._listening).WaitAsync(Bound);
        await first;
        return probe;
    }

    /// <summary>Sends <paramref name="payload"/> on the channel, outside any transaction.</summary>
    public static async Task NotifyAsync(string connectionString, string payload)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT pg_notify(@channel, @payload)", connection);
        command.Parameters.AddWithValue("channel", FeatureWriteNotifications.Channel);
        command.Parameters.AddWithValue("payload", payload);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The next announcement <paramref name="origin"/> sent (others' are skipped), heard within <see cref="Bound"/>.</summary>
    public async Task<FeatureWriteAnnouncement> NextFromAsync(string origin)
    {
        while (true)
        {
            var announcement = await NextAsync();
            if (string.Equals(announcement.Origin, origin, StringComparison.Ordinal)) return announcement;
        }
    }

    /// <summary>Notifies a sentinel, then answers every announcement heard before it, in order.</summary>
    public async Task<IReadOnlyList<FeatureWriteAnnouncement>> HeardBeforeSentinelAsync()
    {
        var sentinel = "sentinel-" + Guid.NewGuid().ToString("N");
        await NotifyAsync(_connectionString, FeatureWriteNotifications.Encode(FeatureWriteAnnouncement.ForScope(sentinel, Guid.Empty)));

        var heard = new List<FeatureWriteAnnouncement>();
        while (true)
        {
            var announcement = await NextAsync();
            if (string.Equals(announcement.Origin, sentinel, StringComparison.Ordinal)) return heard;

            heard.Add(announcement);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            await _listening;
        }
        catch (OperationCanceledException)
        {
            // Stopped, as asked.
        }

        _stop.Dispose();
    }

    private async Task<FeatureWriteAnnouncement> NextAsync()
    {
        using var timeout = new CancellationTokenSource(Bound);
        try
        {
            return await _heard.Reader.ReadAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            if (_listening.IsFaulted) await _listening;
            throw new TimeoutException($"No feature write announcement was heard within {Bound}.");
        }
    }
}
