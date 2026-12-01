using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Providers;
using GeoAssets.Shared.Services.LayerLegend;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>Finds the pool entry a legend item's style is edited on (XD01-506). Pure over the pool's entries.</summary>
public static class LayerStyleSources
{
    /// <summary>
    /// The source of <paramref name="key"/>: among <paramref name="entries"/> (by position) the entries of the key's tenant
    /// (<see cref="LayerLegendSources.Classify"/>, ignoring case; WMS entries never) that serve its asset type — an enabled
    /// kernel or silo entry first, then any enabled one, then any. <c>null</c> when no entry serves it.
    /// </summary>
    public static LayerStyleSource? Find(IEnumerable<ProviderEntry> entries, LayerLegendItemKey key)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(key);
        var candidates = entries
            .OrderBy(e => e.Position)
            .Select(e => (Entry: e, Class: LayerLegendSources.Classify(e)))
            .Where(c => c.Class.Kind != LayerLegendSourceKind.Wms && LayerLegendTenant.Same(c.Class.TenantDomain, key.TenantDomain))
            .Select(c => (c.Entry, c.Class.Kind, Type: c.Entry.Provider.GetAssetTypes().FirstOrDefault(t => t.Id == key.AssetTypeId)))
            .Where(c => c.Type is not null)
            .ToList();

        var best = candidates
            .OrderBy(c => Rank(c.Entry, c.Kind))
            .Select(c => ((ProviderEntry Entry, LayerLegendSourceKind Kind, AssetType? Type)?)c)
            .FirstOrDefault();
        if (best is not { } chosen) return null;

        var provider = chosen.Entry.Provider;
        var assetType = chosen.Type!;
        return new LayerStyleSource(
            chosen.Entry,
            chosen.Kind,
            LayerLegendTenant.Normalize(key.TenantDomain),
            assetType,
            provider.GetLayers(),
            [.. provider.GetLayerRules(assetType.Id).Where(r => r.AssetTypeId == assetType.Id)],
            (provider.UnwrapToConcrete() as IRemoteAssetProvider)?.BaseAddress);
    }

    private static int Rank(ProviderEntry entry, LayerLegendSourceKind kind) =>
        (entry.IsEnabled ? 0 : 2) + (kind is LayerLegendSourceKind.Kernel or LayerLegendSourceKind.Silo ? 0 : 1);
}
