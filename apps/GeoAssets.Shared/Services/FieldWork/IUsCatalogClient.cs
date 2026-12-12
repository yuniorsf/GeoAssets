using GeoAssets.Core.Models;
using GeoAssets.FieldService.Contractors;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>XD01-645: the organization's US catalog on FieldService — <c>/api/field-service/us-catalog</c>.</summary>
public interface IUsCatalogClient
{
    /// <summary>One page of the catalog's versions, by item code then effective date; <paramref name="itemCodePrefix"/> narrows it.</summary>
    Task<PagedResult<UsCatalogEntry>> GetPageAsync(string? itemCodePrefix, int page, int pageSize, CancellationToken ct = default);

    /// <summary>Adds an item, or a newer version of one (the version in effect is closed where it starts).</summary>
    Task<UsCatalogWriteOutcome> AddAsync(UsCatalogEntryRequest request, CancellationToken ct = default);

    /// <summary>Corrects one version's text and factors in place.</summary>
    Task<UsCatalogWriteOutcome> EditAsync(Guid id, UsCatalogEntryEdit edit, CancellationToken ct = default);
}
