using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.Shared.Tests.Services.Offline;

internal sealed class InMemorySyncCursorStore : ILocalSyncCursorStore
{
    private DateTime _last = DateTime.MinValue;

    public Task<DateTime> GetLastSyncedUtcAsync(CancellationToken ct = default) => Task.FromResult(_last);
    public Task SetLastSyncedUtcAsync(DateTime lastSyncedUtc, CancellationToken ct = default) { _last = lastSyncedUtc; return Task.CompletedTask; }
}
