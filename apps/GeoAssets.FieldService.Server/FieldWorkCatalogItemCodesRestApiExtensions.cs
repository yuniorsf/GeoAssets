using GeoAssets.Core.Models;
using GeoAssets.FieldService.Contractors;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Mvc;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// XD01-674: <c>GET /api/field-service/orders/{id}/us-catalog-items</c> — the item codes an order's crew records its BoQ
/// lines with (<see cref="FieldWorkTransitionRestApiExtensions"/>): the codes and descriptions in effect today in the order
/// organization's US catalog, never a unit, factor or rate (<see cref="IOrderUsCatalogCodes"/>). Paged in the store, by
/// code (<c>page</c> from 1, <c>pageSize</c> default 50, at most 100; <c>itemCode</c> a code prefix). Only for a caller who
/// may work the order — <see cref="FieldServiceCrossOrganizationAccess.MayTakeActionAsync"/> with
/// <see cref="OrderAction.Execute"/>, as the photo route: its own organization's, or a contractor's technician on its
/// distributor's order under the grant's scope; anything else is 404, as on every crew route.
/// </summary>
internal static class FieldWorkCatalogItemCodesRestApiExtensions
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;

    public static IEndpointRouteBuilder MapFieldWorkCatalogItemCodesApi(
        this IEndpointRouteBuilder routes,
        string prefix = "/api/field-service/orders")
    {
        routes.MapGet($"{prefix}/{{serviceOrderId}}/us-catalog-items", ListAsync)
            .WithName("ListFieldWorkOrderCatalogItemCodes")
            .WithSummary("Lists one page of the item codes and descriptions in effect in the order organization's US catalog.")
            .Produces<PagedResult<UsCatalogItemCode>>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound);

        return routes;
    }

    private static async Task<IResult> ListAsync(
        string serviceOrderId,
        string? itemCode,
        int? page,
        int? pageSize,
        IServiceOrderRepository serviceOrders,
        [FromServices] FieldServiceCrossOrganizationAccess access,
        IOrderUsCatalogCodes catalog,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        var pageNumber = page ?? 1;
        var size = pageSize ?? DefaultPageSize;
        if (pageNumber < 1 || size < 1 || size > MaxPageSize)
            return Results.BadRequest($"page must be at least 1 and pageSize between 1 and {MaxPageSize}.");

        var order = await serviceOrders.GetByIdAsync(serviceOrderId, ct).ConfigureAwait(false);
        if (order is null || !await access.MayTakeActionAsync(order, OrderAction.Execute, ct).ConfigureAwait(false))
            return Results.NotFound();

        var codes = await catalog.GetPageAsync(
            order.Id, order.OrganizationId, string.IsNullOrWhiteSpace(itemCode) ? null : itemCode.Trim(),
            timeProvider.GetUtcNow().UtcDateTime, pageNumber, size, ct).ConfigureAwait(false);
        return Results.Ok(codes);
    }
}
