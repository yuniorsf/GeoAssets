namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>A class of an asset type's <see cref="Core.Models.ProjectClassificationScheme"/> in the legend (XD01-504).</summary>
/// <param name="TenantDomain">The silo's host name; <c>null</c> = the shared kernel.</param>
/// <param name="AssetTypeId">The classified asset type.</param>
/// <param name="Index">The class's index in the scheme's classes.</param>
/// <param name="Label">Legend text.</param>
/// <param name="Count">Features in the class when computed; <c>null</c> when unknown.</param>
/// <param name="Visible">Whether the class is drawn.</param>
/// <param name="Selectable">Whether its features can be selected.</param>
/// <param name="Swatch">The class's effective style.</param>
public sealed record LayerLegendClassNode(
    string? TenantDomain,
    Guid AssetTypeId,
    int Index,
    string Label,
    long? Count,
    bool Visible,
    bool Selectable,
    LayerLegendSwatch Swatch)
{
    /// <summary>Whether the class differs from its computed defaults (hidden or not selectable).</summary>
    public bool IsCustomized => !Visible || !Selectable;

    /// <summary>The hook key of this class.</summary>
    public LayerLegendItemKey Key => new(TenantDomain, AssetTypeId, ClassIndex: Index);
}
