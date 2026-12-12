using GeoAssets.Shared.Services.Offline;

namespace GeoAssets.MAUI.Services.Offline;

/// <summary>
/// SQLCipher-backed <see cref="ILocalMediaStagingStore"/> (XD01-243). XD01-652: also the photo's stage, item, last error and
/// whether the server refused it — columns sqlite-net adds to an existing table on open.
/// </summary>
internal sealed class SqliteLocalMediaStagingStore : ILocalMediaStagingStore
{
    public async Task StageAsync(LocalMediaStagingEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        var row = new LocalMediaStagingRow
        {
            Id = entry.Id.ToString("D"),
            ServiceOrderId = entry.ServiceOrderId,
            LocalFilePath = entry.LocalFilePath,
            CapturedAtUtc = entry.CapturedAtUtc,
            UploadAttemptCount = entry.UploadAttemptCount,
            Uploaded = entry.Uploaded,
            Stage = entry.Stage,
            ItemCode = entry.ItemCode,
            LastError = entry.LastError,
            Refused = entry.Refused,
            Slot = entry.Slot,
        };
        await db.InsertOrReplaceAsync(row).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LocalMediaStagingEntry>> GetPendingUploadsAsync(CancellationToken ct = default)
    {
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        var rows = await db.Table<LocalMediaStagingRow>().Where(r => !r.Uploaded).OrderBy(r => r.CapturedAtUtc).ToListAsync().ConfigureAwait(false);
        return [.. rows.Select(ToEntry)];
    }

    public async Task<IReadOnlyList<LocalMediaStagingEntry>> GetUploadedAsync(CancellationToken ct = default)
    {
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        var rows = await db.Table<LocalMediaStagingRow>().Where(r => r.Uploaded).ToListAsync().ConfigureAwait(false);
        return [.. rows.Select(ToEntry)];
    }

    public async Task MarkUploadedAsync(Guid entryId, CancellationToken ct = default)
    {
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        var row = await db.FindAsync<LocalMediaStagingRow>(entryId.ToString("D")).ConfigureAwait(false);
        if (row is null) return;

        row.Uploaded = true;
        row.LastError = null;
        await db.UpdateAsync(row).ConfigureAwait(false);
    }

    public async Task MarkUploadFailedAsync(Guid entryId, string reason, bool refused, CancellationToken ct = default)
    {
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        var row = await db.FindAsync<LocalMediaStagingRow>(entryId.ToString("D")).ConfigureAwait(false);
        if (row is null) return;

        row.UploadAttemptCount += 1;
        row.LastError = reason;
        row.Refused = refused;
        await db.UpdateAsync(row).ConfigureAwait(false);
    }

    public async Task RemoveAsync(Guid entryId, CancellationToken ct = default)
    {
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        await db.DeleteAsync<LocalMediaStagingRow>(entryId.ToString("D")).ConfigureAwait(false);
    }

    private static LocalMediaStagingEntry ToEntry(LocalMediaStagingRow r) => new(
        Guid.Parse(r.Id), r.ServiceOrderId, r.LocalFilePath, r.CapturedAtUtc, r.UploadAttemptCount, r.Uploaded,
        r.Stage, r.ItemCode, r.LastError, r.Refused, r.Slot);
}
