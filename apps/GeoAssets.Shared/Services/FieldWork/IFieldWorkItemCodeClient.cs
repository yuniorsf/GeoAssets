using GeoAssets.Core.Models;
using GeoAssets.FieldService.Contractors;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>XD01-674: the FieldService server's item codes of a field-work order's US catalog.</summary>
public interface IFieldWorkItemCodeClient
{
    /// <summary>
    /// One page (from 1) of the codes in effect in the order's catalog, by code; null when the server answers none for the
    /// caller (the order out of reach). A network failure throws.
    /// </summary>
    Task<PagedResult<UsCatalogItemCode>?> GetPageAsync(string serviceOrderId, int page, int pageSize, CancellationToken ct = default);
}
