using System.Diagnostics.Metrics;

namespace GeoAssets.Server.Modules.PostgresSpatial;

/// <summary>
/// The feature caches' cross-replica instruments (XD01-508), on the domain metrics' <c>GeoAssets</c> meter the host's
/// OpenTelemetry pipeline exports. Tags never carry an organization or a feature id (bounded series). The writers' side,
/// <c>geoassets.feature_cache.announcements.sent</c>, is the provider's (<c>FeatureWriteAnnouncer</c>).
/// <list type="bullet">
///   <item><c>geoassets.feature_cache.announcements.received</c> — announcements heard; tag <c>outcome</c>
///   (<see cref="Applied"/>: another replica's, applied | <see cref="IgnoredOwn"/>: this replica's own, skipped).</item>
///   <item><c>geoassets.feature_cache.refreshes</c> — cache re-reads; tags <c>kind</c> (<see cref="Ids"/>: the announced
///   features | <see cref="Scope"/>: a whole scope | <see cref="Reconcile"/>: every loaded cache, on a (re)subscription or
///   an unreadable announcement) and <c>outcome</c> (<see cref="Completed"/>|<see cref="Failed"/>).</item>
///   <item><c>geoassets.feature_cache.refresh.duration</c> — milliseconds a re-read took; tags <c>kind</c>, <c>outcome</c>.</item>
///   <item><c>geoassets.feature_cache.reconnects</c> — subscriptions lost (or ended by a failed re-read) and retried; each
///   is followed, once subscribed again, by a reconcile.</item>
/// </list>
/// </summary>
public static class FeatureCacheMetrics
{
    public const string MeterName = "GeoAssets";

    public const string ReceivedName = "geoassets.feature_cache.announcements.received";

    public const string RefreshesName = "geoassets.feature_cache.refreshes";

    public const string RefreshDurationName = "geoassets.feature_cache.refresh.duration";

    public const string ReconnectsName = "geoassets.feature_cache.reconnects";

    public const string Applied = "applied";

    public const string IgnoredOwn = "ignored_own";

    public const string Ids = "ids";

    public const string Scope = "scope";

    public const string Reconcile = "reconcile";

    public const string Completed = "completed";

    public const string Failed = "failed";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> Received = Meter.CreateCounter<long>(
        ReceivedName, unit: "{announcements}", description: "Feature write announcements heard (tag: outcome=applied|ignored_own).");

    private static readonly Counter<long> Refreshes = Meter.CreateCounter<long>(
        RefreshesName, unit: "{refreshes}", description: "Feature cache re-reads for other replicas' writes (tags: kind=ids|scope|reconcile, outcome=completed|failed).");

    private static readonly Histogram<double> RefreshDuration = Meter.CreateHistogram<double>(
        RefreshDurationName, unit: "ms", description: "Time a feature cache re-read took (tags: kind, outcome).");

    private static readonly Counter<long> Reconnects = Meter.CreateCounter<long>(
        ReconnectsName, unit: "{reconnects}", description: "Subscriptions to the feature write announcements lost and retried.");

    internal static void Heard(string outcome) =>
        Received.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    internal static void Refreshed(string kind, string outcome, double milliseconds)
    {
        var kindTag = new KeyValuePair<string, object?>("kind", kind);
        var outcomeTag = new KeyValuePair<string, object?>("outcome", outcome);
        Refreshes.Add(1, kindTag, outcomeTag);
        RefreshDuration.Record(milliseconds, kindTag, outcomeTag);
    }

    internal static void Reconnected() => Reconnects.Add(1);
}
