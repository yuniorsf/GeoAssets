using GeoAssets.FieldService.Contractors;

namespace GeoAssets.FieldService.FieldWork;

/// <summary>
/// XD01-652: a signed evidence photo of a field-work order, as stored on the server (its bytes are kept apart, see
/// <see cref="IFieldWorkPhotoStore"/>). <see cref="OrganizationId"/> is the uploader's organization — a contractor's on an
/// order its distributor dispatched to it — and <see cref="OrderOrganizationId"/> the order's, which reads it too.
/// <see cref="ContentHash"/> is the lowercase hex SHA-256 of the bytes, unique per order (an upload repeated is the same
/// photo); <see cref="EvidenceSignature"/> the HMAC signature its EXIF carries, the hash the order's
/// <c>photoEvidenceStages</c> attribute names it by.
/// </summary>
public sealed record FieldWorkPhoto(
    Guid Id,
    string ServiceOrderId,
    Guid OrganizationId,
    Guid OrderOrganizationId,
    PhotoGatingStage Stage,
    string ItemCode,
    string ContentHash,
    string EvidenceSignature,
    long SizeBytes,
    DateTimeOffset CapturedAtUtc,
    DateTimeOffset UploadedAtUtc,
    string UploadedBy);
