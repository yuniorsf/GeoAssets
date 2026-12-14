using System.Text.Json;
using GeoAssets.Core.Services;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.Shared.Services.Offline;

/// <summary>
/// Orchestrates one offline-sync cycle for a MAUI field client (XD01-243): flushes
/// <see cref="ILocalActionOutbox"/> in strict chronological order against
/// <see cref="IFieldServiceSyncClient"/> as a single idempotency-keyed batch (XD01-236 — each
/// item carries its own outbox entry Id, so a reconnect-burst replay of the same batch is
/// deduped server-side instead of double-applied), routes any push conflict through the
/// existing <see cref="ThreeWayConflictReconciler"/> (XD01-223), then pulls server-side deltas
/// since the last successful sync. Pure orchestration over the injected abstractions — no
/// SQLCipher/HTTP concerns of its own, which is what keeps it unit-testable outside MAUI's
/// mobile-only TFMs.
///
/// A failed entry is marked failed and left in the outbox for the caller to decide whether to
/// retry; it is not resubmitted within the same <see cref="SyncAsync"/> call, and one entry's
/// failure never prevents the rest of the batch's own entries from being applied or blocks a
/// subsequent retry from re-sending it alone — the local outbox table only ever marks the
/// entries that actually succeeded or failed, never the whole batch at once.
///
/// XD01-651: first of all, the device's queued field-work actions are replayed through the guarded transition route
/// (<see cref="FieldWorkActionReplayer"/>), when the host registers it; and the pull then leaves the device's copy of an
/// order that still has actions queued as it is (it only refreshes its base snapshot), so a refused action's work stays
/// on the device for the technician.
///
/// XD01-652: before the actions, the device's staged field-work photos are uploaded (<see cref="FieldWorkPhotoUploader"/>),
/// so photo gating on Completed sees them, and each order's actions start from the RowVersion its last upload answered;
/// the pull leaves an order with photos still to upload as it is on the device too; after the pull the open field-work
/// orders' evidence keys are fetched (<see cref="FieldWorkEvidenceKeyCache"/>) so their photos can be signed offline; and
/// last, the uploaded photos of every order whose actions all went through are removed from the device.
///
/// XD01-674: with the evidence keys, the open field-work orders' US catalog item codes are fetched
/// (<see cref="FieldWorkItemCodeCache"/>) so the BoQ picker offers them offline.
/// </summary>
public sealed class MauiSyncGateway(
    ILocalServiceOrderStore localStore,
    ILocalActionOutbox outbox,
    ILocalSyncCursorStore cursorStore,
    IFieldServiceSyncClient syncClient,
    TimeProvider timeProvider,
    FieldWorkActionReplayer? actionReplayer = null,
    FieldWorkPhotoUploader? photoUploader = null,
    FieldWorkEvidenceKeyCache? evidenceKeys = null,
    FieldWorkItemCodeCache? itemCodes = null)
{
    private static readonly JsonSerializerOptions _opts = GeoJsonSerializer.Options;

    /// <summary>The evidence keys (XD01-652) and catalog item codes (XD01-674) of the device's open field-work orders.</summary>
    private async Task RefreshOrderCachesAsync(CancellationToken ct)
    {
        if (evidenceKeys is null && itemCodes is null)
            return;

        var orders = await localStore.GetAllAsync(ct).ConfigureAwait(false);
        if (evidenceKeys is not null)
            await evidenceKeys.RefreshAsync(orders, ct).ConfigureAwait(false);
        if (itemCodes is not null)
            await itemCodes.RefreshAsync(orders, ct).ConfigureAwait(false);
    }

    public async Task<SyncResult> SyncAsync(CancellationToken ct = default)
    {
        var pushed = 0;
        var reconciled = 0;
        var failed = 0;
        var errors = new List<string>();

        var photos = photoUploader is null ? FieldWorkPhotoUpload.None : await photoUploader.UploadAsync(ct).ConfigureAwait(false);
        errors.AddRange(photos.Errors);
        var replay = actionReplayer is null
            ? FieldWorkActionReplay.None
            : await actionReplayer.ReplayAsync(photos.RowVersions, ct).ConfigureAwait(false);
        errors.AddRange(replay.Errors);

        var pending = await outbox.GetPendingInOrderAsync(ct).ConfigureAwait(false);
        if (pending.Count > 0)
        {
            // One batch round-trip, each item carrying its own outbox entry Id as the
            // idempotency key (XD01-236) — a reconnect burst that replays this exact batch
            // (the client never saw the first attempt's ack) is deduped server-side per item,
            // not re-applied. Items are parsed/sent in strict outbox order, but each item's
            // outcome is still independent: one failing never blocks or corrupts the rest.
            var items = pending
                .Select(entry => new PushServiceOrderItem(DeserializeOrder(entry), entry.Id.ToString("D")))
                .ToList();
            var results = await syncClient.PushAsync(items, ct).ConfigureAwait(false);

            for (var i = 0; i < pending.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var result = i < results.Count ? results[i] : null;
                var outcome = await HandlePushResultAsync(pending[i], items[i].Order, result, ct).ConfigureAwait(false);

                pushed += outcome.Pushed;
                reconciled += outcome.Reconciled;
                failed += outcome.Failed;
                if (outcome.Error is not null) errors.Add(outcome.Error);
            }
        }

        var pulledCount = await PullAsync(ct).ConfigureAwait(false);

        return new SyncResult(
            pushed, pulledCount, reconciled, failed, errors, replay.Applied, replay.Failed, photos.Uploaded, photos.Failed);
    }

    /// <summary>
    /// Pulls the server's changes since the last sync — leaving the device's copy of an order with actions queued or photos
    /// to upload as it is — then refreshes the evidence keys and removes the photos no order needs any more.
    /// </summary>
    private async Task<int> PullAsync(CancellationToken ct)
    {
        var sinceUtc = await cursorStore.GetLastSyncedUtcAsync(ct).ConfigureAwait(false);
        var pulled = await syncClient.PullSinceAsync(sinceUtc, ct).ConfigureAwait(false);
        var withActions = actionReplayer is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : await actionReplayer.OrdersWithPendingActionsAsync(ct).ConfigureAwait(false);
        var keptLocal = photoUploader is null
            ? withActions
            : [.. withActions, .. await photoUploader.OrdersWithPhotosToUploadAsync(ct).ConfigureAwait(false)];
        foreach (var remote in pulled)
        {
            if (!keptLocal.Contains(remote.Id))
                await localStore.UpsertAsync(remote, ct).ConfigureAwait(false);
            await localStore.SaveBaseSnapshotAsync(remote, ct).ConfigureAwait(false);
        }

        await cursorStore.SetLastSyncedUtcAsync(timeProvider.GetUtcNow().UtcDateTime, ct).ConfigureAwait(false);

        await RefreshOrderCachesAsync(ct).ConfigureAwait(false);
        if (photoUploader is not null)
            await photoUploader.CleanUpAsync(withActions, ct).ConfigureAwait(false);

        return pulled.Count;
    }

    private static ServiceOrder DeserializeOrder(LocalOutboxEntry entry) =>
        JsonSerializer.Deserialize<ServiceOrder>(entry.ServiceOrderJson, _opts)
            ?? throw new InvalidOperationException($"Outbox entry '{entry.Id}' has no valid ServiceOrder payload.");

    private async Task<(int Pushed, int Reconciled, int Failed, string? Error)> HandlePushResultAsync(
        LocalOutboxEntry entry, ServiceOrder localOrder, RemoteSyncPushResult? result, CancellationToken ct)
    {
        if (result is { Success: true })
        {
            await outbox.MarkDispatchedAsync(entry.Id, ct).ConfigureAwait(false);
            await localStore.SaveBaseSnapshotAsync(localOrder, ct).ConfigureAwait(false);
            return (1, 0, 0, null);
        }

        var error = result?.Error ?? "No result returned for this ServiceOrder.";
        await outbox.MarkFailedAsync(entry.Id, error, ct).ConfigureAwait(false);

        var reconciledOrder = await TryReconcileAsync(localOrder, ct).ConfigureAwait(false);
        if (reconciledOrder is not null)
        {
            await localStore.UpsertAsync(reconciledOrder, ct).ConfigureAwait(false);
            await localStore.SaveBaseSnapshotAsync(reconciledOrder, ct).ConfigureAwait(false);
            return (0, 1, 0, null);
        }

        return (0, 0, 1, $"{localOrder.Id}: {error}");
    }

    private async Task<ServiceOrder?> TryReconcileAsync(ServiceOrder localOrder, CancellationToken ct)
    {
        var baseOrder = await localStore.GetBaseSnapshotAsync(localOrder.Id, ct).ConfigureAwait(false);
        if (baseOrder is null) return null;

        var remoteCandidates = await syncClient.PullSinceAsync(
            baseOrder.UpdatedAt?.AddSeconds(-1) ?? DateTime.MinValue, ct).ConfigureAwait(false);
        var remoteOrder = remoteCandidates.FirstOrDefault(o => string.Equals(o.Id, localOrder.Id, StringComparison.Ordinal));
        if (remoteOrder is null) return null;

        return ThreeWayConflictReconciler.Reconcile(baseOrder, localOrder, remoteOrder, timeProvider);
    }
}
