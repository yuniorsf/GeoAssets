using GeoAssets.Core.Models;
using GeoAssets.FieldService.FieldWork;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-650: the Web's dispatcher reads of FieldService — its organization's field-work orders, one page at a time
/// (<c>GET /api/field-service/orders</c>) — and the dispatch of one to a contractor's technician
/// (<c>POST /api/field-service/orders/{id}/contractor-dispatch</c>, XD01-641).
/// </summary>
public interface IFieldWorkDispatchClient
{
    /// <summary>One page of the field-work orders, newest change first; <paramref name="status"/> null = every state.</summary>
    Task<PagedResult<FieldWorkOrderSummary>> GetOrdersAsync(string? status, int page, int pageSize, CancellationToken ct = default);

    /// <summary>Dispatches <paramref name="orderId"/> to <paramref name="technicianObjectId"/> of <paramref name="contractorOrganizationId"/>.</summary>
    Task<FieldWorkDispatchOutcome> DispatchAsync(
        string orderId, Guid contractorOrganizationId, string technicianObjectId, byte[] rowVersion, CancellationToken ct = default);
}
