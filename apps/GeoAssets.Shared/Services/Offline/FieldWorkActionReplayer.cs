using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Services.FieldWork;

namespace GeoAssets.Shared.Services.Offline;

/// <summary>
/// XD01-651: sends the device's queued field-work actions to the server, through the guarded transition route
/// (<see cref="IFieldWorkTransitionClient"/>) — so the geofence, safety checklist and photo gates decide, as they would
/// online. Per order, in the order they were made: the first with the RowVersion of the order as last pulled (its base
/// snapshot), each next one with the RowVersion the previous answer returned. Each carries its id as idempotency key, so
/// one whose answer was lost is answered as already applied.
/// <list type="bullet">
/// <item>An applied (or duplicate) action leaves the queue.</item>
/// <item>A 409 (the order changed on the server since it was pulled) is retried once with the order's current RowVersion.</item>
/// <item>Any other refusal is marked failed with the server's reason and stops that order's later actions — they depend on
/// it — until the next sync; other orders' actions go on.</item>
/// </list>
/// A network failure throws out of the replay: every action not yet answered stays queued for the next sync.
///
/// XD01-652: an order whose photos were just uploaded starts from the RowVersion the last upload answered
/// (<c>startingRowVersions</c>) — the upload changed the order on the server since it was pulled.
///
/// XD01-653: a FTTH drop-install order's actions go through its own route (<see cref="IFtthDropInstallTransitionClient"/>),
/// where its OPM-budget and evidence-photo guards decide; they wait in the queue on a host that has no FTTH client.
/// </summary>
public sealed class FieldWorkActionReplayer(
    ILocalFieldWorkActionQueue actions,
    IFieldWorkTransitionClient transitions,
    ILocalServiceOrderStore orders,
    IFieldServiceSyncClient syncClient,
    IFtthDropInstallTransitionClient? ftthTransitions = null)
{
    public async Task<FieldWorkActionReplay> ReplayAsync(
        IReadOnlyDictionary<string, byte[]>? startingRowVersions = null, CancellationToken ct = default)
    {
        var pending = await actions.GetPendingInOrderAsync(ct).ConfigureAwait(false);
        var applied = 0;
        var failed = 0;
        var errors = new List<string>();

        foreach (var orderActions in pending.GroupBy(a => a.ServiceOrderId, StringComparer.Ordinal))
        {
            var client = await ClientForAsync(orderActions.Key, ct).ConfigureAwait(false);
            if (client is null) continue;

            var rowVersion = startingRowVersions?.GetValueOrDefault(orderActions.Key)
                ?? await LastPulledRowVersionAsync(orderActions.Key, ct).ConfigureAwait(false);
            foreach (var action in orderActions)
            {
                ct.ThrowIfCancellationRequested();
                var outcome = await SendAsync(client, action, rowVersion, ct).ConfigureAwait(false);
                if (outcome is { Succeeded: false, Conflict: true }
                    && await CurrentRowVersionAsync(orderActions.Key, ct).ConfigureAwait(false) is { } current)
                {
                    outcome = await SendAsync(client, action, current, ct).ConfigureAwait(false);
                }

                if (!outcome.Succeeded)
                {
                    var reason = outcome.RejectionReason ?? "Refused by the server.";
                    await actions.MarkFailedAsync(action.Id, reason, ct).ConfigureAwait(false);
                    failed++;
                    errors.Add($"{action.ServiceOrderId}: {action.FromStatus} → {action.ToStatus}: {reason}");
                    break;
                }

                await actions.MarkAppliedAsync(action.Id, ct).ConfigureAwait(false);
                applied++;
                rowVersion = outcome.NewRowVersion ?? rowVersion;
            }
        }

        return new FieldWorkActionReplay(applied, failed, errors);
    }

    /// <summary>The ids of the orders that still have actions queued (the pull leaves the device's copy of those alone).</summary>
    public async Task<HashSet<string>> OrdersWithPendingActionsAsync(CancellationToken ct = default) =>
        (await actions.GetPendingInOrderAsync(ct).ConfigureAwait(false)).Select(a => a.ServiceOrderId).ToHashSet(StringComparer.Ordinal);

    /// <summary>The route the order's actions replay through: FTTH's for a FTTH order (none without one), else field work's.</summary>
    private async Task<IFieldWorkTransitionClient?> ClientForAsync(string orderId, CancellationToken ct)
    {
        var order = await orders.GetAsync(orderId, ct).ConfigureAwait(false);
        return string.Equals(order?.OrderTypeId, FtthDropInstallOrderTypes.FtthDropInstallId, StringComparison.Ordinal)
            ? ftthTransitions
            : transitions;
    }

    private static Task<FieldWorkTransitionOutcome> SendAsync(
        IFieldWorkTransitionClient client, LocalFieldWorkAction action, byte[] rowVersion, CancellationToken ct) =>
        client.AttemptTransitionAsync(
            action.ServiceOrderId, action.ToStatus, rowVersion, action.Attributes,
            action.DeviceLongitude, action.DeviceLatitude, action.Id.ToString("D"), ct);

    private async Task<byte[]> LastPulledRowVersionAsync(string orderId, CancellationToken ct) =>
        (await orders.GetBaseSnapshotAsync(orderId, ct).ConfigureAwait(false))?.RowVersion
        ?? (await orders.GetAsync(orderId, ct).ConfigureAwait(false))?.RowVersion
        ?? [];

    private async Task<byte[]?> CurrentRowVersionAsync(string orderId, CancellationToken ct)
    {
        var lastPulled = await orders.GetBaseSnapshotAsync(orderId, ct).ConfigureAwait(false);
        var changed = await syncClient.PullSinceAsync(lastPulled?.UpdatedAt?.AddSeconds(-1) ?? DateTime.MinValue, ct).ConfigureAwait(false);
        return changed.FirstOrDefault(o => string.Equals(o.Id, orderId, StringComparison.Ordinal))?.RowVersion;
    }
}
