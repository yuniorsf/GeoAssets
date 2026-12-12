using GeoAssets.FieldService.FieldWork;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.FieldService.Persistence;

/// <summary>
/// EF Core <see cref="IFieldWorkPhotoStore"/> over <c>field_service.field_work_photos</c> (XD01-652). The lookup reads the
/// metadata only, never the bytes.
/// </summary>
public sealed class EFFieldWorkPhotoStore(FieldServiceDbContext db) : IFieldWorkPhotoStore
{
    public async Task<FieldWorkPhoto?> FindByContentHashAsync(string serviceOrderId, string contentHash, CancellationToken ct = default)
    {
        db.JoinAmbientTransaction();
        var record = await db.FieldWorkPhotos
            .AsNoTracking()
            .Where(e => e.ServiceOrderId == serviceOrderId && e.ContentHash == contentHash)
            .Select(e => new Entities.FieldWorkPhotoRecord
            {
                Id = e.Id,
                ServiceOrderId = e.ServiceOrderId,
                OrganizationId = e.OrganizationId,
                OrderOrganizationId = e.OrderOrganizationId,
                Stage = e.Stage,
                ItemCode = e.ItemCode,
                Slot = e.Slot,
                ContentHash = e.ContentHash,
                EvidenceSignature = e.EvidenceSignature,
                SizeBytes = e.SizeBytes,
                CapturedAtUtc = e.CapturedAtUtc,
                UploadedAtUtc = e.UploadedAtUtc,
                UploadedBy = e.UploadedBy,
            })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);

        return record is null ? null : FieldWorkPhotoMapper.ToDomain(record);
    }

    public async Task AddAsync(FieldWorkPhoto photo, ReadOnlyMemory<byte> content, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(photo);
        db.JoinAmbientTransaction();
        await db.FieldWorkPhotos.AddAsync(FieldWorkPhotoMapper.ToRecord(photo, content), ct).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
