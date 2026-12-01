using GeoAssets.Core.Models;
using GeoAssets.Shared.Services.LayerLegend;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// What the style drawer (XD01-506) edits: one asset type as one pool entry serves it — the entry of the legend item's tenant,
/// not the active provider — with that entry's layers and the asset type's rules.
/// </summary>
/// <param name="Entry">The pool entry.</param>
/// <param name="Kind">What kind of source the entry is.</param>
/// <param name="TenantDomain">The tenant (normalized; <c>null</c> = the shared kernel).</param>
/// <param name="AssetType">The asset type.</param>
/// <param name="Layers">The entry's layers (styles).</param>
/// <param name="Rules">The asset type's rules, in catalog order.</param>
/// <param name="BaseAddress">The entry's server API base address (a REST entry's); <c>null</c> = not a server.</param>
public sealed record LayerStyleSource(
    ProviderEntry Entry,
    LayerLegendSourceKind Kind,
    string? TenantDomain,
    AssetType AssetType,
    IReadOnlyList<Layer> Layers,
    IReadOnlyList<LayerRule> Rules,
    Uri? BaseAddress)
{
    /// <summary>Whether its attributes can be classified by its server (XD01-502).</summary>
    public bool CanClassify => BaseAddress is not null;

    /// <summary>
    /// Whether its catalog can take a promoted style: the shared kernel's or another writable entry's — never a silo's (a silo
    /// entry drops catalog writes, XD01-484) nor a WMS/WFS entry's.
    /// </summary>
    public bool CanPromote => Kind is LayerLegendSourceKind.Kernel or LayerLegendSourceKind.Other;
}
