using GeoAssets.Provider.PostgreSQL.Repositories;

namespace GeoAssets.Server.Modules.PostgresSpatial;

/// <summary>
/// Keeps this replica subscribed to the other kernel replicas' feature writes (XD01-508): one
/// <see cref="IFeatureWriteFeed.ListenAsync"/> at a time, handing every announcement to <see cref="FeatureCacheSync.ApplyAsync"/>
/// and each subscription to <see cref="FeatureCacheSync.OnSubscribedAsync"/>; a lost subscription (or one a failed re-read
/// ended) is logged, counted (<c>geoassets.feature_cache.reconnects</c>) and retried after
/// <see cref="FeatureCacheSyncOptions.ReconnectDelay"/>, doubling up to <see cref="FeatureCacheSyncOptions.MaxReconnectDelay"/>
/// until one succeeds. Every delay is the <see cref="TimeProvider"/>'s; stopping the host cancels the loop and closes the
/// subscription.
/// </summary>
public sealed partial class FeatureCacheListener : BackgroundService
{
    private readonly IFeatureWriteFeed _feed;
    private readonly FeatureCacheSync _sync;
    private readonly FeatureCacheSyncOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<FeatureCacheListener> _logger;

    public FeatureCacheListener(
        IFeatureWriteFeed feed, FeatureCacheSync sync, FeatureCacheSyncOptions options, TimeProvider timeProvider, ILogger<FeatureCacheListener> logger)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _feed = feed;
        _sync = sync;
        _options = options.Validated();
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = _options.ReconnectDelay;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _feed.ListenAsync(
                    async ct =>
                    {
                        await _sync.OnSubscribedAsync(ct).ConfigureAwait(false);
                        delay = _options.ReconnectDelay;
                    },
                    _sync.ApplyAsync,
                    stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                FeatureCacheMetrics.Reconnected();
                LogSubscriptionLost(_logger, ex, delay.TotalMilliseconds);
            }

            if (!await DelayAsync(delay, stoppingToken).ConfigureAwait(false)) return;
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, _options.MaxReconnectDelay.Ticks));
        }
    }

    /// <summary>Waits <paramref name="delay"/>; <c>false</c> once the host is stopping.</summary>
    private async Task<bool> DelayAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(delay, _timeProvider, stoppingToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The subscription to the other kernel replicas' feature writes was lost; subscribing again in {DelayMilliseconds} ms (every loaded feature cache is then reconciled for the writes announced meanwhile)")]
    private static partial void LogSubscriptionLost(ILogger logger, Exception ex, double delayMilliseconds);
}
