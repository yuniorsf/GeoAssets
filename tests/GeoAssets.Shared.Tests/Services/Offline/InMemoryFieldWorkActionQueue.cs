using GeoAssets.Shared.Services.Offline;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>XD01-651: an in-memory stand-in for the device's queue of field-work actions.</summary>
internal sealed class InMemoryFieldWorkActionQueue : ILocalFieldWorkActionQueue
{
    private readonly List<LocalFieldWorkAction> _pending = [];
    private long _sequence;

    public List<Guid> Applied { get; } = [];

    public Task<long> NextSequenceNumberAsync(CancellationToken ct = default) => Task.FromResult(++_sequence);

    public Task EnqueueAsync(LocalFieldWorkAction action, CancellationToken ct = default)
    {
        _pending.Add(action);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<LocalFieldWorkAction>> GetPendingInOrderAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<LocalFieldWorkAction>>([.. _pending.OrderBy(a => a.SequenceNumber)]);

    public Task MarkAppliedAsync(Guid actionId, CancellationToken ct = default)
    {
        _pending.RemoveAll(a => a.Id == actionId);
        Applied.Add(actionId);
        return Task.CompletedTask;
    }

    public Task MarkFailedAsync(Guid actionId, string error, CancellationToken ct = default)
    {
        var index = _pending.FindIndex(a => a.Id == actionId);
        if (index >= 0) _pending[index] = _pending[index] with { AttemptCount = _pending[index].AttemptCount + 1, LastError = error };
        return Task.CompletedTask;
    }
}
