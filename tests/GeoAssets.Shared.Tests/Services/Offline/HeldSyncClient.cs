using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>A sync client whose pull waits on <see cref="Release"/> while <see cref="Hold"/> is set, and counts pulls.</summary>
internal sealed class HeldSyncClient : IFieldServiceSyncClient
{
    private TaskCompletionSource _gate = CompletedGate();

    public int Pulls { get; private set; }

    public Exception? Failure { get; set; }

    public void Hold() => _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => _gate.TrySetResult();

    public async Task<IReadOnlyList<ServiceOrder>> PullSinceAsync(DateTime sinceUtc, CancellationToken ct = default)
    {
        Pulls++;
        await _gate.Task.ConfigureAwait(false);
        if (Failure is not null) throw Failure;
        return [];
    }

    public Task<IReadOnlyList<RemoteSyncPushResult>> PushAsync(IReadOnlyList<PushServiceOrderItem> items, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<RemoteSyncPushResult>>([]);

    private static TaskCompletionSource CompletedGate()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gate.SetResult();
        return gate;
    }
}
