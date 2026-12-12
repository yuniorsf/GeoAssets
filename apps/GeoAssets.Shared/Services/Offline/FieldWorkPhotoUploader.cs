using GeoAssets.Shared.Services.FieldWork;

namespace GeoAssets.Shared.Services.Offline;

/// <summary>
/// XD01-652: sends the device's staged field-work photos (<see cref="ILocalMediaStagingStore"/>) to the server, oldest
/// first — before sync replays the orders' queued actions, so photo gating on Completed sees them.
/// <list type="bullet">
/// <item>An uploaded (or duplicate) photo is marked uploaded; its file stays until <see cref="CleanUpAsync"/>.</item>
/// <item>A photo the server refuses (too large, not a JPEG, badly signed, the order out of reach) is marked refused with the
/// server's reason — shown on the Sync panel — and stays on the device, never sent again; one whose file is gone, or that
/// names no stage or item, likewise.</item>
/// <item>Any other failure (server unavailable, signed out) records its reason and is retried by the next sync.</item>
/// </list>
/// A network failure throws out of the upload: every photo not yet answered stays staged.
/// </summary>
public sealed class FieldWorkPhotoUploader(ILocalMediaStagingStore staging, IFieldWorkPhotoFiles files, IFieldWorkPhotoClient client)
{
    public async Task<FieldWorkPhotoUpload> UploadAsync(CancellationToken ct = default)
    {
        var pending = await staging.GetPendingUploadsAsync(ct).ConfigureAwait(false);
        var uploaded = 0;
        var failed = 0;
        var errors = new List<string>();
        var rowVersions = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        foreach (var photo in pending.Where(p => !p.Refused).OrderBy(p => p.CapturedAtUtc))
        {
            ct.ThrowIfCancellationRequested();
            var outcome = await SendAsync(photo, ct).ConfigureAwait(false);
            if (outcome.Succeeded)
            {
                await staging.MarkUploadedAsync(photo.Id, ct).ConfigureAwait(false);
                uploaded++;
                if (outcome.RowVersion is { } rowVersion)
                    rowVersions[photo.ServiceOrderId] = rowVersion;
                continue;
            }

            var reason = outcome.RejectionReason ?? "Refused by the server.";
            await staging.MarkUploadFailedAsync(photo.Id, reason, outcome.Refused, ct).ConfigureAwait(false);
            failed++;
            errors.Add($"{photo.ServiceOrderId}: photo {FieldWorkPhotoTarget.Of(photo.Stage, photo.ItemCode, photo.Slot)}: {reason}");
        }

        return new FieldWorkPhotoUpload(uploaded, failed, errors, rowVersions);
    }

    /// <summary>The orders with photos still to upload (the pull leaves the device's copy of those alone).</summary>
    public async Task<HashSet<string>> OrdersWithPhotosToUploadAsync(CancellationToken ct = default) =>
        (await staging.GetPendingUploadsAsync(ct).ConfigureAwait(false))
            .Where(p => !p.Refused)
            .Select(p => p.ServiceOrderId)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Removes from the device the uploaded photos of every order whose sync went through — all but
    /// <paramref name="ordersStillSyncing"/>, those with actions still queued — and answers how many it removed.
    /// </summary>
    public async Task<int> CleanUpAsync(IReadOnlyCollection<string> ordersStillSyncing, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ordersStillSyncing);

        var stillSyncing = ordersStillSyncing.ToHashSet(StringComparer.Ordinal);
        var removed = 0;
        foreach (var photo in await staging.GetUploadedAsync(ct).ConfigureAwait(false))
        {
            if (stillSyncing.Contains(photo.ServiceOrderId)) continue;

            await files.DeleteAsync(photo.LocalFilePath, ct).ConfigureAwait(false);
            await staging.RemoveAsync(photo.Id, ct).ConfigureAwait(false);
            removed++;
        }

        return removed;
    }

    private async Task<FieldWorkPhotoUploadOutcome> SendAsync(LocalMediaStagingEntry photo, CancellationToken ct)
    {
        if (FieldWorkPhotoTarget.Of(photo.Stage, photo.ItemCode, photo.Slot) is not { } target)
            return FieldWorkPhotoUploadOutcome.Failed("The photo names no stage and item, nor slot.", refused: true);

        var content = await files.ReadAsync(photo.LocalFilePath, ct).ConfigureAwait(false);
        if (content is null)
            return FieldWorkPhotoUploadOutcome.Failed("The photo's file is no longer on the device.", refused: true);

        return await client.UploadAsync(photo.ServiceOrderId, target, content, ct).ConfigureAwait(false);
    }
}
