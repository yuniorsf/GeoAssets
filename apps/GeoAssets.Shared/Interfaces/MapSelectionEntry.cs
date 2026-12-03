namespace GeoAssets.Shared.Interfaces;

/// <summary>
/// One selected feature and the source it was selected from (ADR-003 D3, XD01-522): <paramref name="SourceTenantDomain"/>
/// is <c>null</c> for the shared kernel's features, else the distributor silo's tenant domain — the
/// <c>ServiceOrder.SourceTenantDomain</c> an order on it is created with.
/// </summary>
/// <param name="FeatureId">The feature id.</param>
/// <param name="SourceTenantDomain">The silo the feature is drawn from; <c>null</c> = the kernel.</param>
public sealed record MapSelectionEntry(string FeatureId, string? SourceTenantDomain = null);
