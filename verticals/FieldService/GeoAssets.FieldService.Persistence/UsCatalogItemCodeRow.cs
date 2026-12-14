namespace GeoAssets.FieldService.Persistence;

/// <summary>XD01-674: a row of <c>field_service.us_catalog_items_of_order</c> (or of the same read in LINQ).</summary>
internal sealed class UsCatalogItemCodeRow
{
    public string ItemCode { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;
}
