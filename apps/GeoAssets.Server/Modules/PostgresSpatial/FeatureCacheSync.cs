using GeoAssets.Provider.PostgreSQL.Repositories;

namespace GeoAssets.Server.Modules.PostgresSpatial;

/// <summary>
/// Applies the other kernel replicas' committed feature writes to this replica's feature caches (XD01-508), through an
/// <see cref="IFeatureCacheRefresh"/> (the PostgreSQL organization catalogs):
/// <list type="bullet">
///   <item><b>Own</b> announcements (<see cref="Origin"/>) are skipped: this replica refreshed its caches when it wrote.</item>
///   <item><b>Ids</b> (<see cref="FeatureWriteExtent.Features"/>): only those features are re-read, in the announced scope —
///   the shared catalog, or an organization's catalog when this replica has one.</item>
///   <item><b>Scope</b> (<see cref="FeatureWriteExtent.Scope"/>: a load, a clear, an import's completion, or too many ids
///   for one payload): that scope is re-read whole — a store-served organization only drops its by-id cache.</item>
///   <item><b>Unknown</b> (an unreadable payload) and <b>every (re)subscription</b> (<see cref="OnSubscribedAsync"/>): the
///   announcements sent meanwhile are lost, so every loaded cache is reconciled (<see cref="IFeatureCacheRefresh.ReconcileAsync"/>).</item>
/// </list>
/// A failed re-read is counted and rethrown, ending the subscription: <see cref="FeatureCacheListener"/> subscribes again
/// and the reconcile that follows re-reads what the failure left stale. Caches this replica has not loaded are never
/// created. Singleton; called by one listener at a time.
/// </summary>
public sealed partial class FeatureCacheSync
{
    private readonly IFeatureCacheRefresh _caches;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<FeatureCacheSync> _logger;

    /// <param name="caches">The caches to re-read.</param>
    /// <param name="origin">This replica's id in the announcements it sends (<see cref="FeatureWriteAnnouncer.Origin"/>).</param>
    /// <param name="timeProvider">Times the re-reads.</param>
    /// <param name="logger">Logs the subscriptions and the re-reads.</param>
    public FeatureCacheSync(IFeatureCacheRefresh caches, string origin, TimeProvider timeProvider, ILogger<FeatureCacheSync> logger)
    {
        ArgumentNullException.ThrowIfNull(caches);
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _caches = caches;
        Origin = origin;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>This replica's id: its own announcements carry it and are skipped.</summary>
    public string Origin { get; }

    /// <summary>Re-reads what <paramref name="announcement"/> names, unless this replica sent it.</summary>
    public async Task ApplyAsync(FeatureWriteAnnouncement announcement, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(announcement);
        if (string.Equals(announcement.Origin, Origin, StringComparison.Ordinal))
        {
            FeatureCacheMetrics.Heard(FeatureCacheMetrics.IgnoredOwn);
            return;
        }

        FeatureCacheMetrics.Heard(FeatureCacheMetrics.Applied);
        switch (announcement.Extent)
        {
            case FeatureWriteExtent.Features:
                await MeasureAsync(
                    FeatureCacheMetrics.Ids,
                    async token =>
                    {
                        await _caches.RefreshFeaturesAsync(announcement.OrganizationId, announcement.FeatureIds, token).ConfigureAwait(false);
                        return announcement.FeatureIds.Count;
                    },
                    ct).ConfigureAwait(false);
                LogFeaturesRefreshed(_logger, announcement.FeatureIds.Count, announcement.OrganizationId);
                break;

            case FeatureWriteExtent.Scope:
                await MeasureAsync(
                    FeatureCacheMetrics.Scope,
                    async token =>
                    {
                        await _caches.RefreshScopeAsync(announcement.OrganizationId, token).ConfigureAwait(false);
                        return 1;
                    },
                    ct).ConfigureAwait(false);
                LogScopeRefreshed(_logger, announcement.OrganizationId);
                break;

            default:
                var reconciled = await MeasureAsync(FeatureCacheMetrics.Reconcile, _caches.ReconcileAsync, ct).ConfigureAwait(false);
                LogUnreadableReconciled(_logger, reconciled);
                break;
        }
    }

    /// <summary>Subscribed to the announcements (again): every loaded cache is reconciled, for the announcements missed meanwhile.</summary>
    public async Task OnSubscribedAsync(CancellationToken ct)
    {
        var reconciled = await MeasureAsync(FeatureCacheMetrics.Reconcile, _caches.ReconcileAsync, ct).ConfigureAwait(false);
        LogSubscribed(_logger, reconciled);
    }

    private async Task<int> MeasureAsync(string kind, Func<CancellationToken, Task<int>> refresh, CancellationToken ct)
    {
        var started = _timeProvider.GetTimestamp();
        try
        {
            var result = await refresh(ct).ConfigureAwait(false);
            FeatureCacheMetrics.Refreshed(kind, FeatureCacheMetrics.Completed, _timeProvider.GetElapsedTime(started).TotalMilliseconds);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            FeatureCacheMetrics.Refreshed(kind, FeatureCacheMetrics.Failed, _timeProvider.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Subscribed to the other kernel replicas' feature writes; {CacheCount} loaded feature caches reconciled for the writes announced meanwhile")]
    private static partial void LogSubscribed(ILogger logger, int cacheCount);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Re-read {FeatureCount} features another kernel replica wrote in scope {OrganizationId}")]
    private static partial void LogFeaturesRefreshed(ILogger logger, int featureCount, Guid organizationId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Re-read scope {OrganizationId}, which another kernel replica wrote as a whole")]
    private static partial void LogScopeRefreshed(ILogger logger, Guid organizationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An unreadable feature write announcement was heard; {CacheCount} loaded feature caches reconciled")]
    private static partial void LogUnreadableReconciled(ILogger logger, int cacheCount);
}
