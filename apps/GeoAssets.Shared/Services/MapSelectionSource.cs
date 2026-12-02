namespace GeoAssets.Shared.Services;

/// <summary>
/// Where a map box or fence is resolved (XD01-513): the kernel (<see cref="TenantDomain"/> <c>null</c>) or one distributor
/// silo, keeping only <see cref="AssetTypeIds"/> there (<c>null</c> = every type).
/// </summary>
/// <param name="TenantDomain">The silo's host name, as its pool entries name it; <c>null</c> = the kernel.</param>
/// <param name="AssetTypeIds">The asset types to keep, ordinal-sorted and never empty; <c>null</c> = every type.</param>
public sealed record MapSelectionSource(string? TenantDomain, IReadOnlyList<string>? AssetTypeIds);
