namespace GeoAssets.Shared.Interfaces;

/// <summary>The selected ids of one source (XD01-522): see <see cref="IMapSelectionSet.BySource"/>.</summary>
/// <param name="SourceTenantDomain">The silo's tenant domain; <c>null</c> = the shared kernel.</param>
/// <param name="Ids">Its selected ids, in ordinal order.</param>
public sealed record MapSelectionSourceIds(string? SourceTenantDomain, IReadOnlyList<string> Ids);
