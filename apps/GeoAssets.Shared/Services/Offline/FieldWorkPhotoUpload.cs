namespace GeoAssets.Shared.Services.Offline;

/// <summary>
/// XD01-652: what one <see cref="FieldWorkPhotoUploader.UploadAsync"/> did. <see cref="RowVersions"/> holds, per order a
/// photo went up for, the order's RowVersion after its last upload — the one its queued actions are replayed from.
/// </summary>
public sealed record FieldWorkPhotoUpload(int Uploaded, int Failed, IReadOnlyList<string> Errors, IReadOnlyDictionary<string, byte[]> RowVersions)
{
    public static readonly FieldWorkPhotoUpload None = new(0, 0, [], new Dictionary<string, byte[]>(StringComparer.Ordinal));
}
