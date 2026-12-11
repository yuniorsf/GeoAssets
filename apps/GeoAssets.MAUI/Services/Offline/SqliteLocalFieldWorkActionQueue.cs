using System.Text.Json;
using GeoAssets.Shared.Services.Offline;

namespace GeoAssets.MAUI.Services.Offline;

/// <summary>
/// XD01-651: SQLCipher-backed <see cref="ILocalFieldWorkActionQueue"/>, in the device's offline database next to the
/// outbox. The next sequence number is <c>MAX + 1</c> of the table, as <see cref="SqliteLocalActionOutbox"/> does — one app
/// process writes it.
/// </summary>
internal sealed class SqliteLocalFieldWorkActionQueue : ILocalFieldWorkActionQueue
{
    public async Task<long> NextSequenceNumberAsync(CancellationToken ct = default)
    {
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        var max = await db.ExecuteScalarAsync<long>(
            "SELECT COALESCE(MAX(SequenceNumber), 0) FROM local_field_work_actions").ConfigureAwait(false);
        return max + 1;
    }

    public async Task EnqueueAsync(LocalFieldWorkAction action, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        await db.InsertOrReplaceAsync(new LocalFieldWorkActionRow
        {
            Id = action.Id.ToString("D"),
            SequenceNumber = action.SequenceNumber,
            ServiceOrderId = action.ServiceOrderId,
            FromStatus = action.FromStatus,
            ToStatus = action.ToStatus,
            AttributesJson = JsonSerializer.Serialize(action.Attributes),
            DeviceLongitude = action.DeviceLongitude,
            DeviceLatitude = action.DeviceLatitude,
            RecordedAtUtc = action.RecordedAtUtc,
            AttemptCount = action.AttemptCount,
            LastError = action.LastError,
        }).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LocalFieldWorkAction>> GetPendingInOrderAsync(CancellationToken ct = default)
    {
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        var rows = await db.Table<LocalFieldWorkActionRow>()
            .Where(r => !r.Applied)
            .OrderBy(r => r.SequenceNumber)
            .ToListAsync()
            .ConfigureAwait(false);

        return [.. rows.Select(r => new LocalFieldWorkAction(
            Guid.Parse(r.Id), r.SequenceNumber, r.ServiceOrderId, r.FromStatus, r.ToStatus,
            JsonSerializer.Deserialize<Dictionary<string, string>>(r.AttributesJson) ?? [],
            r.DeviceLongitude, r.DeviceLatitude, r.RecordedAtUtc, r.AttemptCount, r.LastError))];
    }

    public async Task MarkAppliedAsync(Guid actionId, CancellationToken ct = default)
    {
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        var row = await db.FindAsync<LocalFieldWorkActionRow>(actionId.ToString("D")).ConfigureAwait(false);
        if (row is null) return;

        row.Applied = true;
        await db.UpdateAsync(row).ConfigureAwait(false);
    }

    public async Task MarkFailedAsync(Guid actionId, string error, CancellationToken ct = default)
    {
        var db = await LocalOfflineDatabase.GetConnectionAsync().ConfigureAwait(false);
        var row = await db.FindAsync<LocalFieldWorkActionRow>(actionId.ToString("D")).ConfigureAwait(false);
        if (row is null) return;

        row.AttemptCount += 1;
        row.LastError = error;
        await db.UpdateAsync(row).ConfigureAwait(false);
    }
}
