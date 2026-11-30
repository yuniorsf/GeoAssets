using System.Collections.Concurrent;
using GeoAssets.Core.Interfaces;

namespace GeoAssets.Provider.Rest.Tests;

/// <summary>The feature events a provider raised, in order: <c>added:{id}</c>, <c>updated:{id}</c>, <c>deleted:{id}</c>,
/// <c>changed</c>.</summary>
internal sealed class FeatureEventLog
{
    private readonly ConcurrentQueue<string> _events = new();

    public FeatureEventLog(IAssetProvider provider)
    {
        provider.FeatureAdded += (_, f) => _events.Enqueue($"added:{f.Id}");
        provider.FeatureUpdated += (_, f) => _events.Enqueue($"updated:{f.Id}");
        provider.FeatureDeleted += (_, id) => _events.Enqueue($"deleted:{id}");
        provider.CollectionChanged += (_, _) => _events.Enqueue("changed");
    }

    public IReadOnlyList<string> Events => [.. _events];
}
