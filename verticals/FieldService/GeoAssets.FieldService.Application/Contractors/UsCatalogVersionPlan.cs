namespace GeoAssets.FieldService.Contractors;

/// <summary>XD01-645: <see cref="UsCatalogRules.PlanNewVersion"/>'s answer — refused, or the version a new one closes (if any).</summary>
public sealed record UsCatalogVersionPlan(bool Refused, UsCatalogItem? ToClose);
