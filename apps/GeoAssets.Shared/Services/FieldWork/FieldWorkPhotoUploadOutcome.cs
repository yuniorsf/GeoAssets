namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-652: the server's answer to one photo upload. On success <see cref="RowVersion"/> is the order's after it (the one
/// its next transition presents) and <see cref="Duplicate"/> tells a photo the server already had. On failure
/// <see cref="RejectionReason"/> says why and <see cref="Refused"/> whether the server refused the photo itself (too large,
/// not a JPEG, badly signed, the order out of reach) rather than failing for now (unavailable, signed out, ...).
/// </summary>
public sealed record FieldWorkPhotoUploadOutcome(bool Succeeded, bool Duplicate, byte[]? RowVersion, string? RejectionReason, bool Refused)
{
    public static FieldWorkPhotoUploadOutcome Stored(byte[] rowVersion, bool duplicate) => new(true, duplicate, rowVersion, null, false);

    public static FieldWorkPhotoUploadOutcome Failed(string reason, bool refused) => new(false, false, null, reason, refused);
}
