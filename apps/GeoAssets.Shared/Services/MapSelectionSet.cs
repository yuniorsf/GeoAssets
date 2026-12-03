using GeoAssets.Shared.Interfaces;

namespace GeoAssets.Shared.Services;

/// <summary>
/// Default <see cref="IMapSelectionSet"/> (XD01-310; sources since XD01-522). Not thread-safe: like the other panel-state
/// services it is mutated only from the renderer's synchronization context.
/// </summary>
public sealed class MapSelectionSet : IMapSelectionSet
{
    /// <summary>Default <see cref="MaxCount"/> — the same bound the server puts on one resolved gesture.</summary>
    public const int DefaultMaxCount = 10_000;

    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _sources = new(StringComparer.Ordinal);

    public MapSelectionSet()
        : this(DefaultMaxCount)
    {
    }

    public MapSelectionSet(int maxCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCount);
        MaxCount = maxCount;
    }

    public IReadOnlySet<string> Ids => _ids;

    public int MaxCount { get; }

    public event Action<MapSelectionChange>? Changed;

    public MapSelectionChange Add(IReadOnlyCollection<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return Add(Kernel(ids));
    }

    public MapSelectionChange Add(IReadOnlyCollection<MapSelectionEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var added = new List<string>();
        var overflow = 0;
        foreach (var entry in Normalize(entries))
        {
            if (_ids.Contains(entry.FeatureId)) continue;
            if (_ids.Count >= MaxCount)
            {
                overflow++;
                continue;
            }

            Hold(entry);
            added.Add(entry.FeatureId);
        }

        return Publish(new MapSelectionChange(added, [], overflow));
    }

    public MapSelectionChange Remove(IReadOnlyCollection<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var removed = Normalize(Kernel(ids)).Select(e => e.FeatureId).Where(Release).ToList();
        return Publish(new MapSelectionChange([], removed, 0));
    }

    public MapSelectionChange Toggle(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return Toggle(new MapSelectionEntry(id));
    }

    public MapSelectionChange Toggle(MapSelectionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(entry.FeatureId);
        if (string.IsNullOrWhiteSpace(entry.FeatureId)) return MapSelectionChange.None;

        return _ids.Contains(entry.FeatureId) ? Remove([entry.FeatureId]) : Add([entry]);
    }

    public MapSelectionChange Replace(IReadOnlyCollection<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return Replace(Kernel(ids));
    }

    public MapSelectionChange Replace(IReadOnlyCollection<MapSelectionEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var wanted = Normalize(entries).ToList();
        var overflow = Math.Max(0, wanted.Count - MaxCount);
        var kept = wanted.Take(MaxCount).ToList();
        var keptIds = new HashSet<string>(kept.Select(e => e.FeatureId), StringComparer.Ordinal);

        var removed = _ids.Where(id => !keptIds.Contains(id)).ToList();
        var added = kept.Where(e => !_ids.Contains(e.FeatureId)).Select(e => e.FeatureId).ToList();

        foreach (var id in removed) Release(id);
        foreach (var entry in kept) Hold(entry);

        return Publish(new MapSelectionChange(added, removed, overflow));
    }

    public MapSelectionChange Clear()
    {
        var removed = _ids.ToList();
        _ids.Clear();
        _sources.Clear();
        return Publish(new MapSelectionChange([], removed, 0));
    }

    public string? SourceOf(string featureId)
    {
        ArgumentNullException.ThrowIfNull(featureId);
        return _sources.GetValueOrDefault(featureId);
    }

    public IReadOnlyList<MapSelectionSourceIds> BySource() =>
    [
        .. _ids
            .GroupBy(id => _sources.GetValueOrDefault(id), StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key is not null)
            .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new MapSelectionSourceIds(group.Key, [.. group.Order(StringComparer.Ordinal)])),
    ];

    private static MapSelectionEntry[] Kernel(IReadOnlyCollection<string> ids) => [.. ids.Select(id => new MapSelectionEntry(id))];

    /// <summary>Entries with a non-blank id, the first of each id, in the order given; a blank source is the kernel.</summary>
    private static IEnumerable<MapSelectionEntry> Normalize(IReadOnlyCollection<MapSelectionEntry> entries) =>
        entries
            .Where(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.FeatureId))
            .DistinctBy(entry => entry.FeatureId, StringComparer.Ordinal)
            .Select(entry => string.IsNullOrWhiteSpace(entry.SourceTenantDomain)
                ? entry with { SourceTenantDomain = null }
                : entry with { SourceTenantDomain = entry.SourceTenantDomain.Trim() });

    private void Hold(MapSelectionEntry entry)
    {
        _ids.Add(entry.FeatureId);
        if (entry.SourceTenantDomain is { } source) _sources[entry.FeatureId] = source;
        else _sources.Remove(entry.FeatureId);
    }

    private bool Release(string id)
    {
        _sources.Remove(id);
        return _ids.Remove(id);
    }

    private MapSelectionChange Publish(MapSelectionChange change)
    {
        if (change.IsEmpty) return MapSelectionChange.None;

        Changed?.Invoke(change);
        return change;
    }
}
