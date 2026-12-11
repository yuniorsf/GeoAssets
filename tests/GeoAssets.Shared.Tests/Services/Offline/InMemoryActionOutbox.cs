using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.Shared.Tests.Services.Offline;

internal sealed class InMemoryActionOutbox : ILocalActionOutbox
{
    private readonly List<LocalOutboxEntry> _entries = [];

    public void Seed(LocalOutboxEntry entry) => _entries.Add(entry);
    public Task<long> NextSequenceNumberAsync(CancellationToken ct = default) => Task.FromResult((long)_entries.Count + 1);
    public Task EnqueueAsync(LocalOutboxEntry entry, CancellationToken ct = default) { _entries.Add(entry); return Task.CompletedTask; }
    public Task<IReadOnlyList<LocalOutboxEntry>> GetPendingInOrderAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<LocalOutboxEntry>>([.. _entries.OrderBy(e => e.SequenceNumber)]);
    public Task MarkDispatchedAsync(Guid entryId, CancellationToken ct = default) { _entries.RemoveAll(e => e.Id == entryId); return Task.CompletedTask; }
    public Task MarkFailedAsync(Guid entryId, string error, CancellationToken ct = default) => Task.CompletedTask;
}
