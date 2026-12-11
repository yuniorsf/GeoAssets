using GeoAssets.Shared.Services.Offline;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.Shared.Components.Offline;

/// <summary>
/// XD01-644: the offline sync's state for the technician — "Sync now" (disabled while a sync runs), when a sync last got
/// through, how many outbox entries are still to be sent, and each entry that failed with its error and attempts. It
/// reloads the outbox when a run of <see cref="OfflineSyncCoordinator"/> starts or ends. XD01-651: the field-work actions
/// queued on the device (<see cref="ILocalFieldWorkActionQueue"/>, when the host keeps one) count as waiting too, and a
/// refused one is listed with its transition and the server's reason. XD01-652: so do the field-work photos waiting for
/// upload (<see cref="ILocalMediaStagingStore"/>, when the host keeps one), and a photo whose upload failed is listed with its
/// stage, item and reason.
/// </summary>
public partial class SyncStatusPanel
{
    [Inject] private OfflineSyncCoordinator Coordinator { get; set; } = null!;
    [Inject] private ILocalActionOutbox Outbox { get; set; } = null!;
    [Inject] private IServiceProvider Services { get; set; } = null!;

    private IReadOnlyList<LocalOutboxEntry> _pending = [];
    private List<LocalOutboxEntry> _failed = [];
    private IReadOnlyList<LocalFieldWorkAction> _pendingActions = [];
    private List<LocalFieldWorkAction> _failedActions = [];
    private List<LocalMediaStagingEntry> _pendingPhotos = [];
    private List<LocalMediaStagingEntry> _failedPhotos = [];

    private int PendingCount => _pending.Count + _pendingActions.Count + _pendingPhotos.Count;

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
        _pendingActions = Services.GetService<ILocalFieldWorkActionQueue>() is { } actions ? await actions.GetPendingInOrderAsync() : [];
        _failedActions = [.. _pendingActions.Where(a => a.AttemptCount > 0)];
        var photos = Services.GetService<ILocalMediaStagingStore>() is { } staging ? await staging.GetPendingUploadsAsync() : [];
        _pendingPhotos = [.. photos.Where(p => !p.Refused)];
        _failedPhotos = [.. photos.Where(p => p.LastError is not null)];
    }
}
