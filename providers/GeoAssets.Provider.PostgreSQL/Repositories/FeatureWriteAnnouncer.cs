using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// Announces this replica's committed feature writes to the other kernel replicas over the GeoAssets database (XD01-508):
/// <c>pg_notify</c> on <see cref="FeatureWriteNotifications.Channel"/>, sent on the write's own connection inside the
/// write's own transaction — PostgreSQL delivers it only when that transaction commits, so a rolled-back write is never
/// announced and a committed one always is. <see cref="Origin"/> identifies this replica; its own announcements come back
/// to it and are skipped. Given to <see cref="PostgresAssetProvider"/> (single, bulk, load and clear writes),
/// <see cref="PostgresAssetMutationBatchApplier"/> (once per batch) and <see cref="PostgresFeatureBulkImporter"/> (an
/// import's completion, as its whole scope); without one, nothing is announced. Counter
/// <c>geoassets.feature_cache.announcements.sent</c> (tags <c>writer</c>, <c>extent</c> = <c>features</c>|<c>scope</c>):
/// announcements queued with their write's transaction. Thread-safe.
/// </summary>
public sealed class FeatureWriteAnnouncer
{
    /// <summary>The meter the counter is created on — the domain metrics' meter the host exports.</summary>
    public const string MeterName = "GeoAssets";

    public const string SentCounterName = "geoassets.feature_cache.announcements.sent";

    /// <summary>Tag <c>extent</c>: an announcement naming its features.</summary>
    public const string FeaturesExtent = "features";

    /// <summary>Tag <c>extent</c>: an announcement naming its whole scope.</summary>
    public const string ScopeExtent = "scope";

    private const string NotifySql = "SELECT pg_notify({0}, {1})";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> Sent = Meter.CreateCounter<long>(
        SentCounterName,
        unit: "{announcements}",
        description: "Feature write announcements queued with their write's transaction (tags: writer, extent=features|scope).");

    /// <param name="origin">This replica's id in its announcements.</param>
    public FeatureWriteAnnouncer(string origin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);
        Origin = origin;
    }

    /// <summary>This replica's id in the announcements it sends.</summary>
    public string Origin { get; }

    /// <summary>An announcer with a new random <see cref="Origin"/> — one per process.</summary>
    public static FeatureWriteAnnouncer ForNewReplica() => new(Guid.NewGuid().ToString("N"));

    /// <summary>The announcement of a write of <paramref name="featureIds"/> (<c>null</c> = the whole scope) in <paramref name="organizationId"/>'s scope.</summary>
    public FeatureWriteAnnouncement AnnouncementOf(Guid organizationId, IReadOnlyCollection<string>? featureIds) =>
        featureIds is null
            ? FeatureWriteAnnouncement.ForScope(Origin, organizationId)
            : FeatureWriteAnnouncement.ForFeatures(Origin, organizationId, featureIds);

    /// <summary>Queues the announcement on <paramref name="database"/>'s connection, in its current transaction; nothing for no ids.</summary>
    internal void Announce(DatabaseFacade database, Guid organizationId, IReadOnlyCollection<string>? featureIds, string writer)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (featureIds is { Count: 0 }) return;

        var payload = FeatureWriteNotifications.Encode(AnnouncementOf(organizationId, featureIds), out var sent);
        database.ExecuteSqlRaw(NotifySql, FeatureWriteNotifications.Channel, payload);
        Count(writer, sent);
    }

    /// <summary><see cref="Announce"/>, asynchronously.</summary>
    internal async Task AnnounceAsync(
        DatabaseFacade database, Guid organizationId, IReadOnlyCollection<string>? featureIds, string writer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (featureIds is { Count: 0 }) return;

        var payload = FeatureWriteNotifications.Encode(AnnouncementOf(organizationId, featureIds), out var sent);
        await database.ExecuteSqlRawAsync(NotifySql, [FeatureWriteNotifications.Channel, payload], ct).ConfigureAwait(false);
        Count(writer, sent);
    }

    private static void Count(string writer, FeatureWriteExtent sent) =>
        Sent.Add(
            1,
            new KeyValuePair<string, object?>("writer", writer),
            new KeyValuePair<string, object?>("extent", sent == FeatureWriteExtent.Features ? FeaturesExtent : ScopeExtent));
}
