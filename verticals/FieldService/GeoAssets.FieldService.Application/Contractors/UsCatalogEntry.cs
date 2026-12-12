namespace GeoAssets.FieldService.Contractors;

/// <summary>XD01-645: one US catalog version as the catalog routes answer it and the Web shows it.</summary>
public sealed record UsCatalogEntry(
    Guid Id,
    string ItemCode,
    string Description,
    string Unit,
    decimal BaseUsFactor,
    decimal RegionalMultiplier,
    decimal MonetaryConversionRate,
    DateTime EffectiveFrom,
    DateTime? EffectiveTo)
{
    public static UsCatalogEntry From(UsCatalogItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new(item.Id, item.ItemCode, item.Description, item.Unit, item.BaseUsFactor, item.RegionalMultiplier,
            item.MonetaryConversionRate, item.EffectiveFrom, item.EffectiveTo);
    }
}
