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
    /// <summary>
    /// XD01-645: the order's Bill-of-Quantities lines (<see cref="ServiceOrderBoqAttributes.BoqLinesKey"/>) — what an
    /// inspection posts against the US catalog; empty when the order has none or they don't parse.
    /// </summary>
    public IReadOnlyList<FieldWorkBoqLine> BoqLines { get; init; } = [];

    public static FieldWorkOrderSummary From(IServiceOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        var contractor = order.Attributes.TryGetValue(ServiceOrderBoqAttributes.ContractorOrganizationIdKey, out var raw)
            && Guid.TryParse(raw, out var id) ? id : (Guid?)null;
        return new FieldWorkOrderSummary(
            order.Id, order.Title, order.OrderTypeId, order.Status, order.AssignedTo, contractor,
            order.CreatedAt, order.UpdatedAt, order.ScheduledAt, order.RowVersion)
        {
            BoqLines = BoqLinesOf(order),
        };
    }

    private static IReadOnlyList<FieldWorkBoqLine> BoqLinesOf(IServiceOrder order)
    {
        try
        {
            return [.. ServiceOrderBoqAttributes.ReadBoqLines(order.Attributes).Select(l => new FieldWorkBoqLine(l.ItemCode, l.Quantity))];
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException)
        {
            return [];
        }
    }
}
