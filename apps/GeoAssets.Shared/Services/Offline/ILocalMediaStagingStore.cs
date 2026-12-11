namespace GeoAssets.Shared.Services.Offline;

/// <summary>Local staging store for evidence photos pending upload (XD01-243; used by XD01-652's field-work photos).</summary>
public interface ILocalMediaStagingStore
{
    Task StageAsync(LocalMediaStagingEntry entry, CancellationToken ct = default);

    /// <summary>Every photo not uploaded yet, the refused ones included, oldest first.</summary>
    Task<IReadOnlyList<LocalMediaStagingEntry>> GetPendingUploadsAsync(CancellationToken ct = default);

    /// <summary>The photos already uploaded and still on the device.</summary>
    Task<IReadOnlyList<LocalMediaStagingEntry>> GetUploadedAsync(CancellationToken ct = default);

    Task MarkUploadedAsync(Guid entryId, CancellationToken ct = default);

    /// <summary>
    /// Records a failed upload: one more attempt and its <paramref name="reason"/>; <paramref name="refused"/> when the
    /// server refused the photo itself, so it is not sent again.
    /// </summary>
    Task MarkUploadFailedAsync(Guid entryId, string reason, bool refused, CancellationToken ct = default);

    /// <summary>Forgets the entry (its file is the caller's to delete).</summary>
    Task RemoveAsync(Guid entryId, CancellationToken ct = default);
}
