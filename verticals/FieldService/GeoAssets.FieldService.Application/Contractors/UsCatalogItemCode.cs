namespace GeoAssets.FieldService.Contractors;

/// <summary>
/// XD01-674: one item code of an order's US catalog as the order's crew sees it — the code and its description, never its
/// unit, factors or rates (<see cref="UsCatalogItem"/>), which stay the order organization's.
/// </summary>
public sealed record UsCatalogItemCode(string ItemCode, string Description);
