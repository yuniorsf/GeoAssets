namespace GeoAssets.IpBilling.Models;

/// <summary>
/// Idempotency and audit record for each <see cref="Faturamento"/> ledger posting triggered by
/// validating an IP-billing <c>ServiceOrder</c>. Enforces <c>Unique(ServiceOrderId, Competencia)</c>
/// so retrying a <see cref="FaturamentoPostingMode.Accumulate"/> validation never double-counts kWh.
/// </summary>
public sealed class FaturamentoPosting
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public required string ServiceOrderId { get; set; }

    public required Guid MunicipioId { get; set; }

    /// <summary>Billing period, "yyyy-MM" (e.g. "2026-03").</summary>
    public required string Competencia { get; set; }

    public required FaturamentoPostingMode Mode { get; set; }

    public decimal DeltaOrBaselineKwh { get; set; }

    public decimal ResultingKwh { get; set; }

    public DateTimeOffset PostedAt { get; set; }

    /// <summary>
    /// <c>true</c> when <see cref="DeltaOrBaselineKwh"/> came from a provisional Fiscalização/
    /// Ofício conversion — at least one point had no lamp detail and was converted with the
    /// applicable chart's mean watts-per-point instead of its real lamp wattage (XD01-301) — so
    /// the posting can be found and recalculated later. Always <c>false</c> for Levantamento
    /// (<see cref="FaturamentoPostingMode.Set"/>) and manual (<see cref="FaturamentoPostingMode.Overwrite"/>)
    /// postings.
    /// </summary>
    public bool IsProvisional { get; set; }

    /// <summary>
    /// Days of back-billing a Fiscalização/Ofício (<see cref="FaturamentoPostingMode.Accumulate"/>)
    /// posting was computed with (XD01-320), kept so a later recalculation with a Distribuidora's
    /// real lamp chart changes only the wattage, never the window. <c>null</c> for any other
    /// posting, and for an inspection posting made before XD01-320.
    /// </summary>
    public int? RetroactiveDays { get; set; }

    /// <summary>
    /// The competência ("yyyy-MM") of the validated Levantamento the window of
    /// <see cref="RetroactiveDays"/> was anchored at; <c>null</c> when it had no anchor (no prior
    /// validated Levantamento, zero days) or the posting stores no window.
    /// </summary>
    public string? RetroactiveAnchorCompetencia { get; set; }
}
