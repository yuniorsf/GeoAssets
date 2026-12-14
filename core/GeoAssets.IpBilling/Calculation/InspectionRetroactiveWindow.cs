namespace GeoAssets.IpBilling.Calculation;

/// <summary>
/// The back-billing window a Fiscalização/Ofício posting's retroactive kWh covers (XD01-320):
/// <paramref name="Days"/> from the first day of <paramref name="AnchorCompetencia"/> — the
/// competência of the Município's most recent validated Levantamento before the order's — to the
/// first day of the order's competência, capped at <see cref="IpEnergyMath.RetroactiveCapDays"/>.
/// <paramref name="AnchorCompetencia"/> is <c>null</c> (and <paramref name="Days"/> zero) when no
/// validated Levantamento precedes it. See <see cref="InspectionLedgerPoster"/>.
/// </summary>
public sealed record InspectionRetroactiveWindow(int Days, string? AnchorCompetencia);
