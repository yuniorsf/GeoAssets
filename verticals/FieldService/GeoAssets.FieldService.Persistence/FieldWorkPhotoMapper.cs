using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.FieldService.Persistence.Entities;

namespace GeoAssets.FieldService.Persistence;

internal static class FieldWorkPhotoMapper
{
    public static FieldWorkPhoto ToDomain(FieldWorkPhotoRecord record) => new(
        record.Id,
        record.ServiceOrderId,
        record.OrganizationId,
        record.OrderOrganizationId,
        record.Stage is null ? null : Enum.Parse<PhotoGatingStage>(record.Stage),
        record.ItemCode,
        record.ContentHash,
        record.EvidenceSignature,
        record.SizeBytes,
        record.CapturedAtUtc,
        record.UploadedAtUtc,
        record.UploadedBy,
        record.Slot is null ? null : Enum.Parse<FtthEvidenceSlot>(record.Slot));

    public static FieldWorkPhotoRecord ToRecord(FieldWorkPhoto photo, ReadOnlyMemory<byte> content) => new()
    {
        Id = photo.Id,
        ServiceOrderId = photo.ServiceOrderId,
        OrganizationId = photo.OrganizationId,
        OrderOrganizationId = photo.OrderOrganizationId,
        Stage = photo.Stage?.ToString(),
        Slot = photo.Slot?.ToString(),
        ItemCode = photo.ItemCode,
        ContentHash = photo.ContentHash,
        EvidenceSignature = photo.EvidenceSignature,
        SizeBytes = photo.SizeBytes,
        Content = content.ToArray(),
        CapturedAtUtc = photo.CapturedAtUtc,
        UploadedAtUtc = photo.UploadedAtUtc,
        UploadedBy = photo.UploadedBy,
    };
}
