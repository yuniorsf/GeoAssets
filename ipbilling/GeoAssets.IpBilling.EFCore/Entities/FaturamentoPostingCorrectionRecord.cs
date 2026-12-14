using GeoAssets.IpBilling.Models;

namespace GeoAssets.IpBilling.Persistence.Entities;

/// <summary>EF entity for the <c>FaturamentoPostingCorrections</c> audit table (XD01-320).</summary>
internal sealed class FaturamentoPostingCorrectionRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid RunId { get; set; }

    public Guid DistribuidoraId { get; set; }

    public Guid PostingId { get; set; }

    public string ServiceOrderId { get; set; } = string.Empty;

    public Guid MunicipioId { get; set; }

    public string Competencia { get; set; } = string.Empty;

    public InspectionRecalculationOutcome Outcome { get; set; }

    public bool WasProvisional { get; set; }

    public decimal OldKwh { get; set; }

    public decimal NewKwh { get; set; }

    public decimal DifferenceKwh { get; set; }

    public int? OldRetroactiveDays { get; set; }

    public string? OldAnchorCompetencia { get; set; }

    public int NewRetroactiveDays { get; set; }

    public string? NewAnchorCompetencia { get; set; }

    public decimal? StandardWattsPerPoint { get; set; }

    public Guid? SupersededByPostingId { get; set; }

    public string RequestedBy { get; set; } = string.Empty;

    public DateTimeOffset AppliedAt { get; set; }
}
