using GeoAssets.Core.Models;

namespace GeoAssets.Workflow.Orders;

/// <summary>
/// XD01-650: a page of the caller's organization's service orders, read in the store rather than enumerated — the paged
/// list a dispatcher works from. The orders carry no action log, dispatches or features: a list, not a detail read.
/// </summary>
public interface IServiceOrderPageReader
{
    /// <summary>The page <paramref name="query"/> names, with the count of every order it matches.</summary>
    Task<PagedResult<IServiceOrder>> GetPageAsync(ServiceOrderPageQuery query, CancellationToken ct);
}
