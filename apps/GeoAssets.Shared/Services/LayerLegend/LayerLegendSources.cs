using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Providers;

namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>
/// Reads the provider pool's entries as legend sources (XD01-504), in pool order. Each entry's concrete provider (under its
/// decorators) names its kind and tenant: a raster-only provider (<see cref="ProviderRenderCapabilities.RasterTiles"/> without
/// <see cref="ProviderRenderCapabilities.VectorFeatures"/>, read from its capabilities — Shared never type-tests for a WMS
/// provider, XD01-422) or a <c>wms</c> plugin entry is a WMS source (no asset types — its raster isn't styled per type), a
/// <c>wfs</c> plugin entry a WFS source (WMS and WFS: their <c>tenantDomain</c> value),
/// an <see cref="IRemoteAssetProvider"/> a silo (its <see cref="IRemoteAssetProvider.TenantDomain"/>) or the shared kernel,
/// any other entry an <see cref="LayerLegendSourceKind.Other"/> source of the kernel's scope.
/// Every scope edit is keyed by tenant, so <see cref="FromPool"/> merges the entries of one tenant (XD01-506): every
/// <see cref="LayerLegendSourceKind.Kernel"/> entry is one source, every <see cref="LayerLegendSourceKind.Silo"/> entry of one
/// domain (ignoring case) one source (<see cref="Merge"/>); WMS, WFS and other entries stay one source each.
/// </summary>
public static class LayerLegendSources
{
    /// <summary>The plugin id of the WMS provider.</summary>
    public const string WmsPluginId = "wms";

    /// <summary>The plugin id of the WFS provider.</summary>
    public const string WfsPluginId = "wfs";

    /// <summary>The entry value holding a WMS or WFS entry's tenant domain.</summary>
    public const string TenantDomainValue = "tenantDomain";

    /// <summary>
    /// The legend sources of <paramref name="entries"/>, by <see cref="ProviderEntry.Position"/>, the kernel's entries merged
    /// into one source and each silo's into one (<see cref="Merge"/>), at the position of the first.
    /// </summary>
    public static IReadOnlyList<LayerLegendSourceInput> FromPool(IEnumerable<ProviderEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return Merge([.. entries.OrderBy(e => e.Position).Select(FromEntry)]);
    }

    /// <summary>
    /// <paramref name="sources"/> (in order) with the <see cref="LayerLegendSourceKind.Kernel"/> sources merged into one and the
    /// <see cref="LayerLegendSourceKind.Silo"/> sources of one domain (ignoring case) into one (XD01-506): at the first's place,
    /// with its id, name and domain, enabled when any merged entry is, the asset types, layers and rules united by id (the
    /// first's wins) and <see cref="LayerLegendSourceInput.MergedEntryIds"/> naming every merged entry. Other sources are kept
    /// as they are; a tenant with one entry is unchanged.
    /// </summary>
    public static IReadOnlyList<LayerLegendSourceInput> Merge(IReadOnlyList<LayerLegendSourceInput> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var result = new List<LayerLegendSourceInput>(sources.Count);
        var groups = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            if (GroupKey(source) is not { } key)
            {
                result.Add(source);
                continue;
            }

            if (groups.TryGetValue(key, out var index))
            {
                result[index] = Combine(result[index], source);
                continue;
            }

            groups[key] = result.Count;
            result.Add(source);
        }

        return result;
    }

    private static string? GroupKey(LayerLegendSourceInput source) => source.Kind switch
    {
        LayerLegendSourceKind.Kernel => "kernel",
        LayerLegendSourceKind.Silo => "silo:" + LayerLegendTenant.Normalize(source.TenantDomain),
        _ => null,
    };

    private static LayerLegendSourceInput Combine(LayerLegendSourceInput first, LayerLegendSourceInput next) =>
        first with
        {
            IsEnabled = first.IsEnabled || next.IsEnabled,
            AssetTypes = UnionById(first.AssetTypes, next.AssetTypes, t => t.Id),
            Layers = UnionById(first.Layers, next.Layers, l => l.Id),
            Rules = UnionById(first.Rules, next.Rules, r => r.Id),
            MergedEntryIds = [.. first.EntryIds, .. next.EntryIds],
        };

    private static List<T> UnionById<T>(IReadOnlyList<T> first, IReadOnlyList<T> next, Func<T, Guid> id) =>
        [.. first.Concat(next).DistinctBy(id)];

    /// <summary>The legend source of one pool entry.</summary>
    public static LayerLegendSourceInput FromEntry(ProviderEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var (kind, tenant) = Classify(entry);
        if (kind == LayerLegendSourceKind.Wms)
            return new LayerLegendSourceInput(entry.Id, entry.Name, kind, tenant, entry.IsEnabled, [], [], []);

        var provider = entry.Provider;
        var assetTypes = provider.GetAssetTypes();
        var rules = assetTypes.SelectMany(t => provider.GetLayerRules(t.Id)).ToList();
        return new LayerLegendSourceInput(entry.Id, entry.Name, kind, tenant, entry.IsEnabled, assetTypes, provider.GetLayers(), rules);
    }

    /// <summary>The kind and tenant domain (<c>null</c> = the shared kernel) of <paramref name="entry"/>.</summary>
    public static (LayerLegendSourceKind Kind, string? TenantDomain) Classify(ProviderEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var tenantValue = LayerLegendTenant.Normalize(entry.Values.GetValueOrDefault(TenantDomainValue));
        var capabilities = entry.Provider.GetRenderCapabilities();
        var rasterOnly = (capabilities & ProviderRenderCapabilities.RasterTiles) != ProviderRenderCapabilities.None
            && (capabilities & ProviderRenderCapabilities.VectorFeatures) == ProviderRenderCapabilities.None;
        if (rasterOnly || string.Equals(entry.PluginId, WmsPluginId, StringComparison.OrdinalIgnoreCase))
            return (LayerLegendSourceKind.Wms, tenantValue);

        if (string.Equals(entry.PluginId, WfsPluginId, StringComparison.OrdinalIgnoreCase))
            return (LayerLegendSourceKind.Wfs, tenantValue);

        var concrete = entry.Provider.UnwrapToConcrete();

        if (concrete is IRemoteAssetProvider remote)
        {
            var tenant = LayerLegendTenant.Normalize(remote.TenantDomain);
            return (tenant is null ? LayerLegendSourceKind.Kernel : LayerLegendSourceKind.Silo, tenant);
        }

        return (LayerLegendSourceKind.Other, null);
    }
}
