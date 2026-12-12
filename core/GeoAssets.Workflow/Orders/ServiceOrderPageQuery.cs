namespace GeoAssets.Workflow.Orders;

/// <summary>
/// XD01-650: one page of the caller's organization's service orders for <see cref="IServiceOrderPageReader"/>, newest change
/// first. <see cref="OrderTypeIdPrefix"/> keeps the order types whose id starts with it (e.g. <c>field-work</c>, every
/// field-work type); <see cref="Status"/> one state. <see cref="Page"/> is 1-based; <see cref="PageSize"/> is at most
/// <see cref="MaxPageSize"/>.
/// </summary>
public sealed record ServiceOrderPageQuery(string? OrderTypeIdPrefix, string? Status, int Page, int PageSize)
{
    public const int MaxPageSize = 100;
}
