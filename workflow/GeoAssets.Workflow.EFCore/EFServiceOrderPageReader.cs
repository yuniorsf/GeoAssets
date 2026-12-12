using GeoAssets.Core.Models;
using GeoAssets.Workflow.Orders;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.Workflow.Persistence;

/// <summary>
/// XD01-650: <see cref="IServiceOrderPageReader"/> over <see cref="ServiceOrderDbContext"/> — filtered, counted and paged
/// in SQL, under the context's tenant filter (the caller's organization's orders only), newest change first
/// (<c>UpdatedAt</c>, else <c>CreatedAt</c>), then by id.
/// </summary>
public sealed class EFServiceOrderPageReader(ServiceOrderDbContext db) : IServiceOrderPageReader
{
    public async Task<PagedResult<IServiceOrder>> GetPageAsync(ServiceOrderPageQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.PageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.PageSize, ServiceOrderPageQuery.MaxPageSize);

        var orders = db.ServiceOrders.AsNoTracking();
        if (!string.IsNullOrEmpty(query.OrderTypeIdPrefix))
            orders = orders.Where(o => o.OrderTypeId.StartsWith(query.OrderTypeIdPrefix));
        if (!string.IsNullOrEmpty(query.Status))
            orders = orders.Where(o => o.Status == query.Status);

        var total = await orders.CountAsync(ct).ConfigureAwait(false);
        var records = await orders
            .OrderByDescending(o => o.UpdatedAt ?? o.CreatedAt)
            .ThenBy(o => o.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(ct).ConfigureAwait(false);

        return new PagedResult<IServiceOrder>
        {
            Items = [.. records.Select(r => (IServiceOrder)ServiceOrderMapper.ToDomain(r, []))],
            TotalCount = total,
        };
    }
}
