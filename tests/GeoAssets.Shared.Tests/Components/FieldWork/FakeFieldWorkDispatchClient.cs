using GeoAssets.Core.Models;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Services.FieldWork;

namespace GeoAssets.Shared.Tests.Components.FieldWork;

/// <summary>XD01-650: an in-memory <see cref="IFieldWorkDispatchClient"/> — the orders it pages, and the outcome a dispatch gets.</summary>
internal sealed class FakeFieldWorkDispatchClient : IFieldWorkDispatchClient
{
    public List<FieldWorkOrderSummary> Orders { get; } = [];

    public FieldWorkDispatchOutcome Outcome { get; set; } = new(FieldWorkDispatchResult.Dispatched, "Dispatched", [9]);

    public List<(string? Status, int Page, int PageSize)> Reads { get; } = [];

    public List<(string OrderId, Guid Contractor, string Technician, byte[] RowVersion)> Dispatches { get; } = [];

    public Task<PagedResult<FieldWorkOrderSummary>> GetOrdersAsync(string? status, int page, int pageSize, CancellationToken ct = default)
    {
        Reads.Add((status, page, pageSize));
        var matching = Orders.Where(o => status is null || string.Equals(o.Status, status, StringComparison.Ordinal)).ToList();
        return Task.FromResult(new PagedResult<FieldWorkOrderSummary>
        {
            Items = [.. matching.Skip((page - 1) * pageSize).Take(pageSize)],
            TotalCount = matching.Count,
        });
    }

    public Task<FieldWorkDispatchOutcome> DispatchAsync(
        string orderId, Guid contractorOrganizationId, string technicianObjectId, byte[] rowVersion, CancellationToken ct = default)
    {
        Dispatches.Add((orderId, contractorOrganizationId, technicianObjectId, rowVersion));
        if (Outcome.Result == FieldWorkDispatchResult.Dispatched)
        {
            var index = Orders.FindIndex(o => string.Equals(o.Id, orderId, StringComparison.Ordinal));
            if (index >= 0) Orders[index] = Orders[index] with { Status = "Dispatched", AssignedTo = technicianObjectId };
        }

        return Task.FromResult(Outcome);
    }

    public static FieldWorkOrderSummary Order(string id, string status = "Scheduled", string orderTypeId = "field-work") =>
        new(id, $"Order {id}", orderTypeId, status, null, null, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), null, null, [1, 2]);
}
