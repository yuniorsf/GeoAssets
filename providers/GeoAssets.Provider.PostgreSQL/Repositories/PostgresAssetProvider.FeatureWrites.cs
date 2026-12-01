namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// Feature writes across kernel replicas (XD01-508). Built with a <see cref="FeatureWriteAnnouncer"/>, each write that
/// changes features (<see cref="Add"/>, <see cref="Update"/>, <see cref="AddRange"/>, <see cref="Delete"/> — by id;
/// <see cref="Clear"/>, <see cref="LoadAll"/> — the whole scope) runs in a transaction that also announces it, so the
/// announcement is delivered exactly when the write commits. Inside a transaction its caller owns (as
/// <see cref="PostgresAssetMutationBatchApplier"/>'s), the written ids are kept instead and the caller announces them,
/// once, with <see cref="AnnounceDeferredFeatureWritesAsync"/> before its commit. Built without one, the writes run as
/// before.
///
/// <para>The other side — another replica's write heard here — re-reads only what this provider holds:
/// <c>RefreshFeaturesAsync</c> (by id) and <see cref="ReloadLoadedCacheAsync"/> (the whole scope). A whole-cache load
/// publishes its rows only when no write dropped or re-read the cache while it read them (<c>_cacheChanges</c>), so a
/// reload racing a write never brings back the rows from before it.</para>
/// </summary>
public sealed partial class PostgresAssetProvider
{
    /// <summary>How many times a whole-cache load reads the rows again when writes keep changing the cache meanwhile.</summary>
    private const int MaxWarmAttempts = 3;

    private readonly FeatureWriteAnnouncer? _featureWrites;
    private readonly HashSet<string> _deferredWrittenIds = new(StringComparer.Ordinal);
    private bool _deferredWholeScope;

    // Guards publishing a whole-cache load against the writes and refreshes that changed the cache since it began reading.
    private readonly Lock _cacheGate = new();
    private long _cacheChanges;

    /// <summary>Whether the whole cache is loaded (rather than not yet loaded, dropped by a write, or served from PostgreSQL).</summary>
    internal bool HoldsWholeCache => Volatile.Read(ref _cache) is not null;

    /// <summary>
    /// Announces what this provider's writes kept while inside its caller's transaction — call right before that
    /// transaction commits, on its connection, so the announcement is delivered with the commit (and never without it);
    /// nothing when there is none or no announcer.
    /// </summary>
    internal Task AnnounceDeferredFeatureWritesAsync(string writer, CancellationToken ct)
    {
        if (_featureWrites is null || (!_deferredWholeScope && _deferredWrittenIds.Count == 0)) return Task.CompletedTask;

        IReadOnlyCollection<string>? ids = _deferredWholeScope ? null : [.. _deferredWrittenIds];
        _deferredWrittenIds.Clear();
        _deferredWholeScope = false;
        return _featureWrites.AnnounceAsync(_db.Database, WriterOrganization, ids, writer, ct);
    }

    /// <summary>
    /// Re-reads what this provider holds after another replica's write of its whole scope, or a missed one: served from
    /// PostgreSQL, it only drops its by-id cache; built with <see cref="OrganizationCatalogOptions"/>, it counts its rows
    /// again and reloads its whole cache or moves to store reads (<see cref="PrepareReadsAsync"/> — so a catalog an import
    /// grew is never loaded whole); otherwise its whole cache, when loaded, is read again. A whole cache never loaded stays
    /// so.
    /// </summary>
    internal Task ReloadLoadedCacheAsync(CancellationToken ct)
    {
        if (_storeReads)
        {
            InvalidateByIdCache();
            return Task.CompletedTask;
        }

        if (_readLimits is not null) return PrepareReadsAsync(ct);

        return HoldsWholeCache ? WarmCacheAsync(ct) : Task.CompletedTask;
    }

    /// <summary>Drops the by-id cache (a store-served provider's), marking the change for a load under way.</summary>
    private void InvalidateByIdCache()
    {
        MarkCacheChanged();
        _byId?.Clear();
    }

    /// <summary>Marks a change of the cache for a whole-cache load under way (<see cref="WarmCacheAsync"/>), which then reads again.</summary>
    private void MarkCacheChanged()
    {
        lock (_cacheGate)
            _cacheChanges++;
    }

    /// <summary>
    /// Saves a feature write <paramref name="stage"/> describes: without an announcer, as it always was; with one, in a
    /// transaction (<see cref="SaveChangesInTransaction"/>) that announces <paramref name="written"/>.
    /// </summary>
    private void SaveFeatureChanges(Action stage, WrittenFeatures written)
    {
        if (_featureWrites is null)
        {
            stage();
            SaveChanges();
            return;
        }

        SaveChangesInTransaction(stage, written);
    }

    /// <summary>Keeps <paramref name="written"/> for <see cref="AnnounceDeferredFeatureWritesAsync"/>; nothing without an announcer.</summary>
    private void DeferFeatureWrites(WrittenFeatures written)
    {
        if (_featureWrites is null) return;

        if (written.Ids is null)
            _deferredWholeScope = true;
        else
            _deferredWrittenIds.UnionWith(written.Ids);
    }

    /// <summary>What a feature write changed: <see cref="Ids"/>, or the whole scope when <c>null</c>.</summary>
    private readonly record struct WrittenFeatures(IReadOnlyCollection<string>? Ids)
    {
        public static WrittenFeatures WholeScope => new(null);

        public static WrittenFeatures Of(IReadOnlyCollection<string> ids) => new(ids);
    }
}
