using GeoAssets.FieldService.Contractors;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.FieldService.FieldWork;

/// <summary>
/// XD01-650: one row of the dispatcher's paged field-work order list (<c>GET /api/field-service/orders</c>) — what the Web
/// shows and dispatches from: the order's state, its technician (<see cref="AssignedTo"/>, an object id) and contractor
/// (<see cref="ServiceOrderBoqAttributes.ContractorOrganizationIdKey"/>) once dispatched, and the <see cref="RowVersion"/>
/// a dispatch presents.
/// </summary>
public sealed record FieldWorkOrderSummary(
    string Id,
    string Title,
    string OrderTypeId,
    string Status,
    string? AssignedTo,
    Guid? ContractorOrganizationId,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    DateTime? ScheduledAt,
    byte[] RowVersion)
{
    public static FieldWorkOrderSummary From(IServiceOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        var contractor = order.Attributes.TryGetValue(ServiceOrderBoqAttributes.ContractorOrganizationIdKey, out var raw)
            && Guid.TryParse(raw, out var id) ? id : (Guid?)null;
        return new FieldWorkOrderSummary(
            order.Id, order.Title, order.OrderTypeId, order.Status, order.AssignedTo, contractor,
            order.CreatedAt, order.UpdatedAt, order.ScheduledAt, order.RowVersion);
    }
}
