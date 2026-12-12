using GeoAssets.Core.Models;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// XD01-650: the dispatcher's list of their organization's field-work orders — <c>GET /api/field-service/orders</c>,
/// every <c>field-work</c> order type (the upstream CTO repair included), optionally one <c>status</c>, paged in the store
/// (<see cref="IServiceOrderPageReader"/>, <c>page</c> from 1, <c>pageSize</c> up to <see cref="ServiceOrderPageQuery.MaxPageSize"/>,
/// default <see cref="DefaultPageSize"/>), newest change first. FieldService publishes no order-type descriptors to the
/// kernel, so the Web's descriptor-routed order list never shows these; the Web's field-work dispatch page reads them here.
/// Only the caller's own organization's orders: the store's tenant filter, as on every FieldService route.
/// </summary>
internal static class FieldWorkOrderListRestApiExtensions
{
    public const int DefaultPageSize = 25;

    public static IEndpointRouteBuilder MapFieldWorkOrderListApi(this IEndpointRouteBuilder routes, string prefix = "/api/field-service/orders")
    {
        routes.MapGet(prefix, ListAsync)
            .WithName("ListFieldWorkOrders")
            .WithSummary("Lists one page of the caller's organization's field-work orders, newest change first.")
            .Produces<PagedResult<FieldWorkOrderSummary>>()
            .Produces(StatusCodes.Status400BadRequest);

        return routes;
    }

    private static async Task<IResult> ListAsync(
        IServiceOrderPageReader reader, string? status, int? page, int? pageSize, CancellationToken ct)
    {
        var pageNumber = page ?? 1;
        var size = pageSize ?? DefaultPageSize;
        if (pageNumber < 1 || size < 1 || size > ServiceOrderPageQuery.MaxPageSize)
            return Results.BadRequest($"page must be at least 1 and pageSize between 1 and {ServiceOrderPageQuery.MaxPageSize}.");

        var result = await reader.GetPageAsync(
            new ServiceOrderPageQuery(FieldWorkOrderTypes.FieldWorkId, string.IsNullOrWhiteSpace(status) ? null : status.Trim(), pageNumber, size), ct)
            .ConfigureAwait(false);

        return Results.Ok(new PagedResult<FieldWorkOrderSummary>
        {
            Items = [.. result.Items.Select(FieldWorkOrderSummary.From)],
            TotalCount = result.TotalCount,
        });
    }
}
