namespace GeoAssets.FieldService.Persistence.Entities;

/// <summary>
/// EF Core entity mapping to the <c>field_work_photos</c> table (XD01-652): one signed evidence photo of a field-work
/// order, its JPEG bytes in <see cref="Content"/>. Kept apart from the domain
/// <see cref="GeoAssets.FieldService.FieldWork.FieldWorkPhoto"/>, as the other records are.
/// </summary>
internal sealed class FieldWorkPhotoRecord
{
    public Guid Id { get; set; } = Guid.Empty;
    public string ServiceOrderId { get; set; } = string.Empty;
    public Guid OrganizationId { get; set; } = Guid.Empty;
    public Guid OrderOrganizationId { get; set; } = Guid.Empty;
    public string? Stage { get; set; }
    public string? ItemCode { get; set; }
    public string? Slot { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public string EvidenceSignature { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public byte[] Content { get; set; } = [];
    public DateTimeOffset CapturedAtUtc { get; set; }
    public DateTimeOffset UploadedAtUtc { get; set; }
    public string UploadedBy { get; set; } = string.Empty;
}
