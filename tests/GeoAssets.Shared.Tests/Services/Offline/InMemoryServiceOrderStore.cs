using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>XD01-644: in-memory stand-ins for the device's offline stores and a sync client whose pull can be held.</summary>
internal sealed class InMemoryServiceOrderStore : ILocalServiceOrderStore
{
    private readonly Dictionary<string, ServiceOrder> _orders = [];
    private readonly Dictionary<string, ServiceOrder> _bases = [];

    public Task<ServiceOrder?> GetAsync(string serviceOrderId, CancellationToken ct = default) => Task.FromResult(_orders.GetValueOrDefault(serviceOrderId));
    public Task<IReadOnlyList<ServiceOrder>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ServiceOrder>>([.. _orders.Values]);
    public Task UpsertAsync(ServiceOrder order, CancellationToken ct = default) { _orders[order.Id] = order; return Task.CompletedTask; }
    public Task<ServiceOrder?> GetBaseSnapshotAsync(string serviceOrderId, CancellationToken ct = default) => Task.FromResult(_bases.GetValueOrDefault(serviceOrderId));
    public Task SaveBaseSnapshotAsync(ServiceOrder order, CancellationToken ct = default) { _bases[order.Id] = order; return Task.CompletedTask; }
}
