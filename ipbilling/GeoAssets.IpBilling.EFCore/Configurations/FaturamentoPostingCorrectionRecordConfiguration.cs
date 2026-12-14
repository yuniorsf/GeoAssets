using GeoAssets.IpBilling.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GeoAssets.IpBilling.Persistence.Configurations;

internal sealed class FaturamentoPostingCorrectionRecordConfiguration
    : IEntityTypeConfiguration<FaturamentoPostingCorrectionRecord>
{
    public void Configure(EntityTypeBuilder<FaturamentoPostingCorrectionRecord> b)
    {
        b.ToTable("FaturamentoPostingCorrections");
        b.HasKey(c => c.Id);

        b.Property(c => c.ServiceOrderId).IsRequired().HasMaxLength(64);
        b.Property(c => c.Competencia).IsRequired().HasMaxLength(7); // "yyyy-MM"
        b.Property(c => c.Outcome).IsRequired();
        b.Property(c => c.OldKwh).IsRequired().HasPrecision(14, 4);
        b.Property(c => c.NewKwh).IsRequired().HasPrecision(14, 4);
        b.Property(c => c.DifferenceKwh).IsRequired().HasPrecision(14, 4);
        b.Property(c => c.OldAnchorCompetencia).HasMaxLength(7);
        b.Property(c => c.NewAnchorCompetencia).HasMaxLength(7);
        b.Property(c => c.StandardWattsPerPoint).HasPrecision(14, 4);
        b.Property(c => c.RequestedBy).IsRequired().HasMaxLength(256);
        b.Property(c => c.AppliedAt).IsRequired();

        b.HasOne<FaturamentoPostingRecord>()
         .WithMany()
         .HasForeignKey(c => c.PostingId)
         .OnDelete(DeleteBehavior.Restrict);

        // No foreign key to Distribuidoras: an audit row outlives a deleted Distribuidora.
        b.HasIndex(c => new { c.DistribuidoraId, c.AppliedAt });
        b.HasIndex(c => c.PostingId);
        b.HasIndex(c => c.RunId);
    }
}
