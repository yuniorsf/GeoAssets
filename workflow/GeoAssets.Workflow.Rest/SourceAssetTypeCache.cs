using GeoAssets.Core.Models;

namespace GeoAssets.Workflow.Rest;

/// <summary>
/// The asset types last read per order source (XD01-566) — the kernel (<c>null</c>) and each silo, by tenant domain ignoring
/// case — each kept for <see cref="SourceAssetTypeCacheOptions.TimeToLive"/> by <paramref name="timeProvider"/>'s clock, and at
/// most <see cref="SourceAssetTypeCacheOptions.MaxSources"/> of them: storing one more drops the expired ones first, then the one
/// closest to expiry. A host-wide singleton; thread-safe.
/// </summary>
public sealed class SourceAssetTypeCache
{
    /// <summary>The key of the kernel's catalog: never a tenant domain.</summary>
    private const string KernelKey = "";

    private readonly TimeProvider _timeProvider;
    private readonly SourceAssetTypeCacheOptions _options;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public SourceAssetTypeCache(TimeProvider timeProvider, SourceAssetTypeCacheOptions options)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.IsValid)
            throw new ArgumentException("TimeToLive must be positive and MaxSources at least 1.", nameof(options));

        _timeProvider = timeProvider;
        _options = options;
    }

    /// <summary>How many sources are held now, expired ones included until they are dropped.</summary>
    public int Count
    {
        get
        {
            lock (_gate) return _entries.Count;
        }
    }

    /// <summary>The asset types of <paramref name="sourceTenantDomain"/> while they are fresh; false when absent or expired.</summary>
    public bool TryGet(string? sourceTenantDomain, out IReadOnlyList<AssetType> assetTypes)
    {
        var key = sourceTenantDomain ?? KernelKey;
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                if (entry.ExpiresAt > now)
                {
                    assetTypes = entry.AssetTypes;
                    return true;
                }

                _entries.Remove(key);
            }
        }

        assetTypes = [];
        return false;
    }

    /// <summary>Keeps <paramref name="assetTypes"/> as the asset types of <paramref name="sourceTenantDomain"/> for the time to live.</summary>
    public void Set(string? sourceTenantDomain, IReadOnlyList<AssetType> assetTypes)
    {
        ArgumentNullException.ThrowIfNull(assetTypes);

        var key = sourceTenantDomain ?? KernelKey;
        var now = _timeProvider.GetUtcNow();
        var entry = new Entry([.. assetTypes], now + _options.TimeToLive);
        lock (_gate)
        {
            if (!_entries.ContainsKey(key) && _entries.Count >= _options.MaxSources) MakeRoom(now);
            _entries[key] = entry;
        }
    }

    private void MakeRoom(DateTimeOffset now)
    {
        foreach (var expired in _entries.Where(e => e.Value.ExpiresAt <= now).Select(e => e.Key).ToList())
            _entries.Remove(expired);

        if (_entries.Count < _options.MaxSources) return;

        var soonest = _entries.MinBy(e => e.Value.ExpiresAt).Key;
        _entries.Remove(soonest);
    }

    private sealed record Entry(IReadOnlyList<AssetType> AssetTypes, DateTimeOffset ExpiresAt);
}
