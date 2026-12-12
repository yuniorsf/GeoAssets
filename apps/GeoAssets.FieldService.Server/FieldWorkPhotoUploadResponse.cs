namespace GeoAssets.FieldService.Server;

/// <summary>
/// XD01-652: the answer to a photo upload. <see cref="Duplicate"/> is true when the order already held a photo with these
/// bytes; <see cref="RowVersion"/> is the order's after the upload, the one the device's next transition must present.
/// A gating photo names its <see cref="Stage"/> and <see cref="ItemCode"/>, a FTTH evidence photo its <see cref="Slot"/> (XD01-653).
/// </summary>
internal sealed record FieldWorkPhotoUploadResponse(
    Guid PhotoId, string ServiceOrderId, string? Stage, string? ItemCode, string ContentHash, bool Duplicate, byte[] RowVersion,
    string? Slot = null);
