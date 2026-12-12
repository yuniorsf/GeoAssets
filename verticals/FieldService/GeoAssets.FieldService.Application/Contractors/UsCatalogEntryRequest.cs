namespace GeoAssets.FieldService.Contractors;

/// <summary>
/// XD01-645: a new US catalog version — a new item code, or a newer version of one, effective from
/// <see cref="EffectiveFrom"/> (<see cref="UsCatalogRules.PlanNewVersion"/>).
/// </summary>
public sealed record UsCatalogEntryRequest(
    string ItemCode,
    string? Description,
    string Unit,
    decimal BaseUsFactor,
    decimal RegionalMultiplier,
    decimal MonetaryConversionRate,
    DateTime EffectiveFrom);
