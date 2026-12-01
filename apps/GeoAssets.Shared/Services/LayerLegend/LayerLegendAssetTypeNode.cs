using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>An asset type of a source in the legend (XD01-504) — one <see cref="ProjectLayerOverride"/> row of the scope.</summary>
/// <param name="TenantDomain">The silo's host name; <c>null</c> = the shared kernel.</param>
/// <param name="AssetType">The asset type.</param>
/// <param name="SortOrder">The effective draw order (higher = drawn on top): the override's, else the one its position gives.</param>
/// <param name="Visible">Whether it is drawn.</param>
/// <param name="Selectable">Whether its features can be selected.</param>
/// <param name="HasOverride">Whether the scope holds a <see cref="ProjectLayerOverride"/> for it.</param>
/// <param name="HasStyleOverride">Whether that override changes its style.</param>
/// <param name="Swatch">Its effective style.</param>
/// <param name="Rules">Its rules, in effective priority order.</param>
/// <param name="Classification">Its classification in the scope, if any.</param>
/// <param name="Classes">That classification's classes, in legend order (empty without one).</param>
/// <param name="HasLabel">Whether the scope holds a <see cref="ProjectLabelConfig"/> for it (enabled or not).</param>
public sealed record LayerLegendAssetTypeNode(
    string? TenantDomain,
    AssetType AssetType,
    int SortOrder,
    bool Visible,
    bool Selectable,
    bool HasOverride,
    bool HasStyleOverride,
    LayerLegendSwatch Swatch,
    IReadOnlyList<LayerLegendRuleNode> Rules,
    ProjectClassificationScheme? Classification,
    IReadOnlyList<LayerLegendClassNode> Classes,
    bool HasLabel = false)
{
    /// <summary>The asset type's id (the scope's <see cref="ProjectLayerOverride.LayerId"/>).</summary>
    public Guid AssetTypeId => AssetType.Id;

    /// <summary>
    /// Whether anything of the asset type is locally customized: its style, visibility or selectability, a customized rule, a
    /// classification or a label (an order alone is not).
    /// </summary>
    public bool IsCustomized =>
        HasStyleOverride || !Visible || !Selectable || Classification is not null || HasLabel || Rules.Any(r => r.IsCustomized);

    /// <summary>The hook key of this asset type.</summary>
    public LayerLegendItemKey Key => new(TenantDomain, AssetType.Id);
}
