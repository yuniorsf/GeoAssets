using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.LayerScope;

namespace GeoAssets.Shared.Services;

/// <summary>
/// The sources a map gesture is resolved against (XD01-513): one per tenant the map shows — the kernel and each silo, told
/// apart as the legend does (<see cref="LayerLegendSources.Classify"/>, so an <see cref="Core.Interfaces.IRemoteAssetProvider"/>
/// entry, with or without a <see cref="Core.Interfaces.IRemoteAssetProvider.TenantDomain"/>) — from the pool's entries that are
/// open and enabled. WMS, WFS and other entries are no source: their features are not the kernel's or a silo's to resolve.
/// <para>A source leaves out the asset types the layer scope makes unselectable or hidden for its tenant (a type-level
/// <see cref="ProjectLayerOverride"/> with <see cref="ProjectLayerOverride.Selectable"/> or
/// <see cref="ProjectLayerOverride.Visible"/> <c>false</c>): it then keeps the others of its entries' asset types, and is
/// dropped when none is left. Rule- and class-level overrides can't be expressed as an asset-type filter and are not
/// applied.</para>
/// </summary>
public static class MapSelectionSources
{
    /// <summary>The sources of <paramref name="entries"/> under <paramref name="scope"/>, in pool order; empty when the map
    /// shows no kernel or silo entry.</summary>
    public static IReadOnlyList<MapSelectionSource> Plan(IEnumerable<ProviderEntry> entries, ProjectLayerScope? scope)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var tenants = new List<(string? TenantDomain, List<ProviderEntry> Entries)>();
        foreach (var entry in entries.Where(e => e.IsOpen && e.IsEnabled).OrderBy(e => e.Position))
        {
            var (kind, tenantDomain) = LayerLegendSources.Classify(entry);
            if (kind is not (LayerLegendSourceKind.Kernel or LayerLegendSourceKind.Silo)) continue;

            var index = tenants.FindIndex(t => LayerLegendTenant.Same(t.TenantDomain, tenantDomain));
            if (index < 0) tenants.Add((tenantDomain, [entry]));
            else tenants[index].Entries.Add(entry);
        }

        return [.. tenants.Select(t => SourceOf(t.TenantDomain, t.Entries, scope)).OfType<MapSelectionSource>()];
    }

    /// <summary>The source of one tenant's entries, or <c>null</c> when the scope leaves none of their types selectable.</summary>
    private static MapSelectionSource? SourceOf(string? tenantDomain, IReadOnlyList<ProviderEntry> entries, ProjectLayerScope? scope)
    {
        if (TenantLayerScope.For(scope, tenantDomain)?.Layers is not { Count: > 0 } overrides)
            return new MapSelectionSource(tenantDomain, null);

        var assetTypeIds = entries.SelectMany(e => e.Provider.GetAssetTypes()).Select(t => t.Id).Distinct().ToList();
        var kept = assetTypeIds.Where(id => !overrides.TryGetValue(id, out var o) || (o.Selectable && o.Visible)).ToList();
        if (kept.Count == assetTypeIds.Count) return new MapSelectionSource(tenantDomain, null);
        if (kept.Count == 0) return null;

        return new MapSelectionSource(tenantDomain, [.. kept.Select(id => id.ToString()).Order(StringComparer.Ordinal)]);
    }
}
