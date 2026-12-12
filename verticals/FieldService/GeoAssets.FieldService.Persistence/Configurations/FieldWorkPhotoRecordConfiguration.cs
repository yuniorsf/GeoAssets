using GeoAssets.FieldService.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GeoAssets.FieldService.Persistence.Configurations;

internal sealed class FieldWorkPhotoRecordConfiguration : IEntityTypeConfiguration<FieldWorkPhotoRecord>
{
    public void Configure(EntityTypeBuilder<FieldWorkPhotoRecord> b)
    {
        b.ToTable("field_work_photos");
        b.HasKey(e => e.Id);

        b.Property(e => e.ServiceOrderId).IsRequired().HasMaxLength(36);
        b.Property(e => e.OrganizationId).IsRequired();
        b.Property(e => e.OrderOrganizationId).IsRequired();
        // A field-work gating photo has a stage and an item; a FTTH evidence photo a slot (XD01-653) — one or the other.
        b.Property(e => e.Stage).HasMaxLength(16);
        b.Property(e => e.ItemCode).HasMaxLength(64);
        b.Property(e => e.Slot).HasMaxLength(32);
        b.Property(e => e.ContentHash).IsRequired().HasMaxLength(64);
        b.Property(e => e.EvidenceSignature).IsRequired().HasMaxLength(128);
        b.Property(e => e.Content).IsRequired();
        b.Property(e => e.UploadedBy).IsRequired().HasMaxLength(128);

        // An upload repeated is the same photo (XD01-652: idempotent by hash).
        b.HasIndex(e => new { e.ServiceOrderId, e.ContentHash }).IsUnique();
        b.HasIndex(e => e.OrganizationId);
        b.HasIndex(e => e.OrderOrganizationId);
    }
}
