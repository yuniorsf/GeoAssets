namespace GeoAssets.IpBilling.Models;

/// <summary>
/// Audit row of one Fiscalização/Ofício posting in one applied recalculation run (XD01-320): the
/// posting's kWh before and after, the difference posted to the ledger, and the window and chart
/// mean it was recomputed with. The posting itself keeps its id and its unique
/// <c>(ServiceOrderId, Competencia)</c>; on <see cref="InspectionRecalculationOutcome.Applied"/>
/// its <see cref="FaturamentoPosting.DeltaOrBaselineKwh"/> becomes <see cref="NewKwh"/>.
/// </summary>
public sealed class FaturamentoPostingCorrection
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The run every correction of one apply shares.</summary>
    public required Guid RunId { get; set; }

    public required Guid DistribuidoraId { get; set; }

    public required Guid PostingId { get; set; }

    public required string ServiceOrderId { get; set; }

    public required Guid MunicipioId { get; set; }

    /// <summary>The posting's competência, "yyyy-MM" — where the difference is posted.</summary>
    public required string Competencia { get; set; }

    public required InspectionRecalculationOutcome Outcome { get; set; }

    public bool WasProvisional { get; set; }

    public decimal OldKwh { get; set; }

    public decimal NewKwh { get; set; }

    /// <summary><see cref="NewKwh"/> − <see cref="OldKwh"/> as posted to the ledger: zero unless
    /// <see cref="Outcome"/> is <see cref="InspectionRecalculationOutcome.Applied"/>.</summary>
    public decimal DifferenceKwh { get; set; }

    /// <summary>The window stored on the posting before this run; <c>null</c> when it stored none
    /// (posted before XD01-320) — "old window unknown".</summary>
    public int? OldRetroactiveDays { get; set; }

    public string? OldAnchorCompetencia { get; set; }

    public int NewRetroactiveDays { get; set; }

    public string? NewAnchorCompetencia { get; set; }

    /// <summary>The chart's mean watts per point used for points without lamp detail; <c>null</c>
    /// when every point had lamp detail.</summary>
    public decimal? StandardWattsPerPoint { get; set; }

    /// <summary>The later Set/Overwrite posting, when <see cref="Outcome"/> is
    /// <see cref="InspectionRecalculationOutcome.Superseded"/>.</summary>
    public Guid? SupersededByPostingId { get; set; }

    public required string RequestedBy { get; set; }

    public DateTimeOffset AppliedAt { get; set; }
}
