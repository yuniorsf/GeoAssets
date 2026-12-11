using GeoAssets.Shared.Services.Offline;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>XD01-652: an in-memory <see cref="ILocalMediaStagingStore"/>.</summary>
internal sealed class InMemoryMediaStagingStore : ILocalMediaStagingStore
{
    private readonly Dictionary<Guid, LocalMediaStagingEntry> _entries = [];

    public IReadOnlyCollection<LocalMediaStagingEntry> All => _entries.Values;

    public Task StageAsync(LocalMediaStagingEntry entry, CancellationToken ct = default)
    {
        _entries[entry.Id] = entry;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<LocalMediaStagingEntry>> GetPendingUploadsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<LocalMediaStagingEntry>>([.. _entries.Values.Where(e => !e.Uploaded).OrderBy(e => e.CapturedAtUtc)]);

    public Task<IReadOnlyList<LocalMediaStagingEntry>> GetUploadedAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<LocalMediaStagingEntry>>([.. _entries.Values.Where(e => e.Uploaded)]);

    public Task MarkUploadedAsync(Guid entryId, CancellationToken ct = default)
    {
        _entries[entryId] = _entries[entryId] with { Uploaded = true, LastError = null };
        return Task.CompletedTask;
    }

    public Task MarkUploadFailedAsync(Guid entryId, string reason, bool refused, CancellationToken ct = default)
    {
        var entry = _entries[entryId];
        _entries[entryId] = entry with { UploadAttemptCount = entry.UploadAttemptCount + 1, LastError = reason, Refused = refused };
        return Task.CompletedTask;
    }

    public Task RemoveAsync(Guid entryId, CancellationToken ct = default)
    {
        _entries.Remove(entryId);
        return Task.CompletedTask;
    }
}
