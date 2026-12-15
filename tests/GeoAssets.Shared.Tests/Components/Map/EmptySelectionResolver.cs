using GeoAssets.Shared.Interfaces;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>An <see cref="IMapSelectionResolver"/> that resolves every gesture to nothing.</summary>
internal sealed class EmptySelectionResolver : IMapSelectionResolver
{
    public Task<IReadOnlyList<MapSelectionEntry>> ResolveAsync(MapSelectionGesture gesture, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<MapSelectionEntry>>([]);
}
