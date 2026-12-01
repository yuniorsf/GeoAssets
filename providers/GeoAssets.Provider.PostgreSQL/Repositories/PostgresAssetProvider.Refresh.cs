using GeoAssets.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// A targeted refresh after a write committed elsewhere (XD01-507): <see cref="RefreshFeaturesAsync"/> re-reads only the
/// given features from the database and replaces or removes them in this provider's caches, leaving the rest as it is — so
/// the shared catalog, cached whole and long-lived, follows a shared-scope mutation batch that
/// <see cref="PostgresAssetMutationBatchApplier"/> wrote through a provider of its own, without dropping and reloading
/// every shared feature.
/// </summary>
public sealed partial class PostgresAssetProvider
{
    /// <summary>
    /// Re-reads <paramref name="ids"/> through a short-lived context (this provider's scope: its organization's rows, or the
    /// shared ones without one) and brings the whole cache, when loaded, and the by-id cache in line: a feature the
    /// database holds replaces the cached copy (or is added), one it no longer holds is removed. A cache not loaded yet stays
    /// unloaded, and a provider served from PostgreSQL only drops those ids from its by-id cache — neither reads anything
    /// (XD01-508).
    /// </summary>
    internal async Task RefreshFeaturesAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0) return;

        string[] wanted = [.. ids.Distinct(StringComparer.Ordinal)];

        // A whole-cache load under way may have read these rows before their write: it reads again (XD01-508).
        MarkCacheChanged();
        if (!HoldsWholeCache)
        {
            // Nothing to replace: served from PostgreSQL (only its by-id cache holds copies) or not loaded yet.
            _byId?.Remove(wanted);
            return;
        }

        Dictionary<string, Entities.GeoEntityRow> rows;
        var db = NewContext();
        await using (db.ConfigureAwait(false))
        {
            rows = await db.GeoEntities
                .AsNoTracking()
                .Where(e => wanted.Contains(e.Id))
                .ToDictionaryAsync(e => e.Id, StringComparer.Ordinal, ct)
                .ConfigureAwait(false);
        }

        _byId?.Remove(wanted);

        // Copy-on-write: readers keep the dictionary they hold; a concurrent write that dropped or replaced the cache wins.
        while (Volatile.Read(ref _cache) is { } current)
        {
            var next = new Dictionary<string, GeoFeature>(current, StringComparer.Ordinal);
            foreach (var id in wanted)
            {
                if (rows.TryGetValue(id, out var row))
                    next[id] = MapToFeature(row);
                else
                    next.Remove(id);
            }

            if (ReferenceEquals(Interlocked.CompareExchange(ref _cache, next, current), current)) return;
        }
    }
}
