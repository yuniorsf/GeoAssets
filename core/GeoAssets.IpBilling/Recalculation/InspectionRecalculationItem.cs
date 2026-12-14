using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Models;

namespace GeoAssets.IpBilling.Recalculation;

/// <summary>
/// One Fiscalização/Ofício posting in a recalculation preview or run (XD01-320). Either
/// <see cref="Outcome"/> is set, or <see cref="ErrorCode"/> is (and <see cref="NewKwh"/> is
/// <c>null</c>): a posting that could not be recomputed.
/// </summary>
/// <param name="ErrorCode"><c>lamp-not-in-chart</c>, <c>standard-wattage-unavailable</c>,
/// <c>lines-not-found</c> or <c>lines-inconsistent</c>.</param>
public sealed record InspectionRecalculationItem(
    Guid PostingId,
    string ServiceOrderId,
    Guid MunicipioId,
    string Competencia,
    bool WasProvisional,
    decimal OldKwh,
    decimal? NewKwh,
    decimal DifferenceKwh,
    InspectionRecalculationOutcome? Outcome,
    InspectionRetroactiveWindow? OldWindow,
    InspectionRetroactiveWindow? NewWindow,
    decimal? StandardWattsPerPoint,
    Guid? SupersededByPostingId,
    string? ErrorCode = null,
    string? ErrorMessage = null);
