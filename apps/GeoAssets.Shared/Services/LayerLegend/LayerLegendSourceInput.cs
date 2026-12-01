using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>
/// One provider-pool entry as the legend reads it (XD01-504): what <see cref="LayerLegendTreeBuilder.Build"/> takes, so the
/// tree is built without a provider. <see cref="LayerLegendSources.FromPool"/> makes these from a pool.
/// </summary>
/// <param name="EntryId">The <see cref="ProviderEntry.Id"/>.</param>
/// <param name="Name">The entry's name.</param>
/// <param name="Kind">What kind of source it is.</param>
/// <param name="TenantDomain">The silo the entry reads (a host name); <c>null</c> = the shared kernel's scope entries.</param>
/// <param name="IsEnabled">Whether the entry's features are shown (<see cref="ProviderEntry.IsEnabled"/>).</param>
/// <param name="AssetTypes">The entry's asset types, in provider order.</param>
/// <param name="Layers">The entry's layers (styles).</param>
/// <param name="Rules">The entry's layer rules, of every asset type.</param>
public sealed record LayerLegendSourceInput(
    Guid EntryId,
    string Name,
    LayerLegendSourceKind Kind,
    string? TenantDomain,
    bool IsEnabled,
    IReadOnlyList<AssetType> AssetTypes,
    IReadOnlyList<Layer> Layers,
    IReadOnlyList<LayerRule> Rules);
