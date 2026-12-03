using GeoAssets.Core.Models;

namespace GeoAssets.Workflow.Targets;

/// <summary>
/// The asset types of an order's source catalog (ADR-003 D1, XD01-566): the kernel's for a <c>null</c>
/// <see cref="Orders.ServiceOrder.SourceTenantDomain"/>, else that distributor silo's — what says, by their
/// <see cref="AssetType.Roles"/>, which of the order's targets are of a given kind (a pole is an <c>occupiable-support</c>).
/// Read only: a host that holds no catalog of its own reads it remotely, one that does reads its own.
/// </summary>
public interface ISourceAssetTypeReader
{
    /// <summary>Every asset type of the catalog of <paramref name="sourceTenantDomain"/> (<c>null</c> = the kernel).</summary>
    /// <exception cref="SourceAssetTypesUnavailableException">The source's catalog cannot answer now; the caller may retry.</exception>
    /// <exception cref="ArgumentException"><paramref name="sourceTenantDomain"/> is not a tenant domain (a host name).</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    Task<IReadOnlyList<AssetType>> GetAssetTypesAsync(string? sourceTenantDomain, CancellationToken ct);
}
