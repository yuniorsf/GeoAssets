namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>A source group of the legend (XD01-504): one provider-pool entry with its asset types, topmost first.</summary>
/// <param name="EntryId">The pool entry's id.</param>
/// <param name="Name">The entry's name.</param>
/// <param name="Kind">What kind of source it is.</param>
/// <param name="TenantDomain">The silo's host name; <c>null</c> = the shared kernel.</param>
/// <param name="IsEnabled">Whether the entry's features are shown.</param>
/// <param name="AssetTypes">Its asset types, in draw order — the first is drawn on top.</param>
public sealed record LayerLegendSourceNode(
    Guid EntryId,
    string Name,
    LayerLegendSourceKind Kind,
    string? TenantDomain,
    bool IsEnabled,
    IReadOnlyList<LayerLegendAssetTypeNode> AssetTypes);
