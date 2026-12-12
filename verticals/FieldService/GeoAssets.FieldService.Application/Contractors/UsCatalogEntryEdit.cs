namespace GeoAssets.FieldService.Contractors;

/// <summary>
/// XD01-645: a correction of one US catalog version in place — its text and factors; its item code and effective dates
/// stay (a factor revision from a date on is a new version, <see cref="UsCatalogEntryRequest"/>).
/// </summary>
public sealed record UsCatalogEntryEdit(
    string? Description,
    string Unit,
    decimal BaseUsFactor,
    decimal RegionalMultiplier,
    decimal MonetaryConversionRate);
