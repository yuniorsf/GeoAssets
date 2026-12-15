using GeoAssets.Shared.Interfaces;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>An <see cref="IMapTileAccessProvider"/> for a map that draws no tiles: asking it throws.</summary>
internal sealed class UnusedTileAccess : IMapTileAccessProvider
{
    public Task<MapTileAccess> GetAccessAsync(Uri tileUrl, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
