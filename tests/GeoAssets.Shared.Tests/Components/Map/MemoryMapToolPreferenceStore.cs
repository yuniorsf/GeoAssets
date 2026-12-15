using GeoAssets.Shared.Components.Map;
using GeoAssets.Shared.Interfaces;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>XD01-687: an <see cref="IMapToolPreferenceStore"/> in memory, recording every read and write.</summary>
internal sealed class MemoryMapToolPreferenceStore : IMapToolPreferenceStore
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

    public List<string> Reads { get; } = [];

    public List<(string Key, string Value)> Writes { get; } = [];

    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        Reads.Add(key);
        return Task.FromResult(Values.GetValueOrDefault(key));
    }

    public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        Writes.Add((key, value));
        Values[key] = value;
        return Task.CompletedTask;
    }

    /// <summary>What is stored under <paramref name="key"/>, read as the bar reads it.</summary>
    public MapToolPreferences Stored(string key) => MapToolPreferences.FromJson(Values.GetValueOrDefault(key));
}
