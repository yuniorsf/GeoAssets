namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>One <see cref="GeoAssets.Core.Models.LayerRuleCondition"/> as <c>geoassets.maplibre.js</c> compiles it
/// (XD01-503): <see cref="Operator"/> is <c>equals|notEquals|greaterThanOrEqual|lessThanOrEqual</c>.</summary>
public sealed record MapLibreRuleCondition(string Attribute, string Operator, string Value);
