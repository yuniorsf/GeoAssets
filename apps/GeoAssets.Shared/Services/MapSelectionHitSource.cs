using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerLegend;

namespace GeoAssets.Shared.Services;

/// <summary>
/// The source a clicked feature is selected from (ADR-003 D3, XD01-522) — the <see cref="Interfaces.MapSelectionEntry.SourceTenantDomain"/>
/// of a click or context-menu selection.
/// </summary>
public static class MapSelectionHitSource
{
    /// <summary>
    /// <paramref name="tileSet"/> is what the map reports for the hit: the key of the tile set it was drawn from (<c>""</c>
    /// the kernel's, a silo's tenant domain) or <c>null</c> when the providers drew it, i.e. the active entry's own feature.
    /// The result is <c>null</c> for the kernel, else the silo's tenant domain; a feature of an entry that is neither the
    /// kernel nor a silo (a local file, WMS, WFS, …) counts as the kernel's, as it did before sources existed.
    /// </summary>
    public static string? Of(string? tileSet, ProviderEntry? active)
    {
        if (tileSet is not null) return LayerLegendTenant.Normalize(tileSet);
        if (active is null) return null;

        var (kind, tenantDomain) = LayerLegendSources.Classify(active);
        return kind == LayerLegendSourceKind.Silo ? tenantDomain : null;
    }
}
