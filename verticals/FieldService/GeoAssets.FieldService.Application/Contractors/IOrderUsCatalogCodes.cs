using GeoAssets.Core.Models;

namespace GeoAssets.FieldService.Contractors;

/// <summary>
/// XD01-674: the item codes of the US catalog an order's BoQ lines are recorded against — its organization's — read for a
/// caller who may act on the order, which may be another organization (a contractor's technician on its distributor's
/// order). Unlike <see cref="IUsCatalogRepository"/>, not scoped to the caller's tenant: the read names the order and its
/// organization, and answers only the codes and descriptions of the versions in effect at an instant (one per code, the
/// latest that started), only while the order is that organization's.
/// </summary>
public interface IOrderUsCatalogCodes
{
    /// <summary>
    /// One page of the codes in effect at <paramref name="asOfUtc"/> in <paramref name="orderOrganizationId"/>'s catalog, by
    /// code; <paramref name="itemCodePrefix"/> narrows to the codes starting with it (null = every code). Empty when
    /// <paramref name="serviceOrderId"/> is not an order of that organization.
    /// </summary>
    Task<PagedResult<UsCatalogItemCode>> GetPageAsync(
        string serviceOrderId, Guid orderOrganizationId, string? itemCodePrefix, DateTime asOfUtc, int page, int pageSize,
        CancellationToken ct = default);

    /// <summary>The ones of <paramref name="itemCodes"/> not in effect at <paramref name="asOfUtc"/> in that catalog, in their order.</summary>
    Task<IReadOnlyList<string>> FindUnknownAsync(
        string serviceOrderId, Guid orderOrganizationId, IReadOnlyCollection<string> itemCodes, DateTime asOfUtc,
        CancellationToken ct = default);
}
