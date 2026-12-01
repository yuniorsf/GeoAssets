using GeoAssets.Core.Models;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>
/// The catalog writes that promote a style draft to the global catalog (XD01-506), in the order they are made: the new
/// <see cref="AddLayers"/>, then the new <see cref="AddRules"/> (which reference them), then the replaced rules deleted
/// (<see cref="DeleteRuleIds"/>). The catalog API only adds and deletes layers and rules, so a changed rule is replaced by a
/// new one (<see cref="RuleIdMap"/>: old id → new id).
/// </summary>
/// <param name="AddLayers">Layers to add (the promoted styles).</param>
/// <param name="AddRules">Rules to add: the replacements, and a catch-all rule when the asset type's own style changed.</param>
/// <param name="DeleteRuleIds">Rules to delete (the replaced ones).</param>
/// <param name="RuleIdMap">Each replaced rule's id → its replacement's.</param>
public sealed record LayerCatalogPromotionPlan(
    IReadOnlyList<Layer> AddLayers,
    IReadOnlyList<LayerRule> AddRules,
    IReadOnlyList<Guid> DeleteRuleIds,
    IReadOnlyDictionary<Guid, Guid> RuleIdMap)
{
    /// <summary>Whether there is nothing to write.</summary>
    public bool IsEmpty => AddLayers.Count == 0 && AddRules.Count == 0 && DeleteRuleIds.Count == 0;
}
