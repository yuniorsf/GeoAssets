using GeoAssets.Core.Models;

namespace GeoAssets.Core.Interfaces;

/// <summary>
/// What the request's caller may read of other organizations' features besides its own organization's and the shared
/// ones (XD01-497) — on a distributor silo, the owning organization's features an <c>OrganizationGrant</c> reaches. A
/// store's bounded reads (tiles, renders) add them to the request's tenant scope; without a registration they read the
/// tenant scope alone, as before.
/// </summary>
public interface IFeatureReadGrants
{
    /// <summary>The request's grants, at most one per organization; empty when there are none.</summary>
    Task<IReadOnlyList<FeatureReadGrant>> GetAsync(CancellationToken ct);
}
