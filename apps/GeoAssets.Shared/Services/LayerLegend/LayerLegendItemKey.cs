namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>
/// Names one legend item (XD01-504) — what the legend's <c>OnConfigureStyle</c>/<c>OnClassify</c> hooks carry to the style
/// drawer (XD01-506): an asset type (<see cref="RuleId"/> and <see cref="ClassIndex"/> <c>null</c>), one of its rules or one of
/// its classification classes, as served by <see cref="TenantDomain"/> (<c>null</c> = the shared kernel).
/// </summary>
/// <param name="TenantDomain">The silo's host name; <c>null</c> = the shared kernel.</param>
/// <param name="AssetTypeId">The asset type (the scope's <see cref="Core.Models.ProjectLayerOverride.LayerId"/>).</param>
/// <param name="RuleId">The rule, for a rule row.</param>
/// <param name="ClassIndex">The class's index in its scheme, for a class row.</param>
public sealed record LayerLegendItemKey(string? TenantDomain, Guid AssetTypeId, Guid? RuleId = null, int? ClassIndex = null);
