using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// One asset type as a provider of <see cref="TenantDomain"/> (<c>null</c> = the kernel's) serves it, with its rules and
/// the provider's layers — what <see cref="MapLibreLayerScope"/> reads the tile points' markers from (XD01-509).
/// </summary>
public sealed record MapLibreMarkerCatalog(string? TenantDomain, AssetType AssetType, IReadOnlyList<LayerRule> Rules, IReadOnlyList<Layer> Layers);
