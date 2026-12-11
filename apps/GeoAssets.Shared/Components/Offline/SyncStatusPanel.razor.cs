using GeoAssets.Shared.Services.Offline;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.Offline;

/// <summary>
/// XD01-644: the offline sync's state for the technician — "Sync now" (disabled while a sync runs), when a sync last got
/// through, how many outbox entries are still to be sent, and each entry that failed with its error and attempts. It
/// reloads the outbox when a run of <see cref="OfflineSyncCoordinator"/> starts or ends.
/// </summary>
public partial class SyncStatusPanel
{
    [Inject] private OfflineSyncCoordinator Coordinator { get; set; } = null!;
    [Inject] private ILocalActionOutbox Outbox { get; set; } = null!;

    private IReadOnlyList<LocalOutboxEntry> _pending = [];
    private List<LocalOutboxEntry> _failed = [];

    protected override Task OnInitializedAsync()
    {
        Coordinator.Changed += OnCoordinatorChanged;
        return LoadOutboxAsync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Coordinator.Changed -= OnCoordinatorChanged;
        base.Dispose(disposing);
    }

    private Task<OfflineSyncRun> SyncNowAsync() => Coordinator.SyncAsync(OfflineSyncReason.OnDemand);

    private void OnCoordinatorChanged(object? sender, EventArgs e) => _ = InvokeAsync(async () =>
    {
        await LoadOutboxAsync();
        StateHasChanged();
    });

    private async Task LoadOutboxAsync()
    {
        _pending = await Outbox.GetPendingInOrderAsync();
        _failed = [.. _pending.Where(e => e.AttemptCount > 0)];
    }
}
