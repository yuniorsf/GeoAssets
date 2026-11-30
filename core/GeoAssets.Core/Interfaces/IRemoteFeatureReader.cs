using GeoAssets.Core.Models;

namespace GeoAssets.Core.Interfaces;

/// <summary>
/// One feature read from the provider's server by id (XD01-494) — whole and unclipped, as opposed to a tile's or a bounded
/// page's copy — and kept, so the provider's synchronous <see cref="IAssetProvider.GetById"/> answers it afterwards.
/// </summary>
public interface IRemoteFeatureReader
{
    /// <summary>The feature <paramref name="id"/> as the server has it; null when it has none (or, unreachable, none was kept).</summary>
    Task<GeoFeature?> GetByIdAsync(string id, CancellationToken ct = default);
}
