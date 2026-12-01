using GeoAssets.Core.Models;
using GeoAssets.Core.Rendering;

namespace GeoAssets.Shared.Services.LayerScope;

/// <summary>
/// The custom attributes a Project needs in one tenant's vector tiles (XD01-512): what its drawn labels (text and rotation
/// fields), classifications and style rotations (an asset type's and its rules') read, less what the asset type's layer
/// rules read already (the tiles always carry those) — canonicalized as the kernel does (<see cref="TileRequestedProperties"/>)
/// and capped at <see cref="TileRequestedProperties.DefaultMaxCount"/>: the first in canonical order are asked for, the rest
/// stay overlay-only. Pure; the map sends <see cref="MapLibreTilePropertyPlan.Requested"/> as the set's
/// <see cref="MapLibreTileSetScope.Properties"/>, the style drawer marks its attribute pickers with <see cref="AvailabilityOf"/>.
/// </summary>
public static class MapLibreTileProperties
{
    /// <summary>The attributes <paramref name="scope"/> reads from <paramref name="tenantDomain"/>'s features (blank = the kernel's), keys trimmed.</summary>
    public static IReadOnlyList<TileAttributeUse> UsesOf(ProjectLayerScope? scope, string? tenantDomain)
    {
        if (scope is null) return [];
        var uses = new List<TileAttributeUse>();
        void Add(Guid assetTypeId, string? key)
        {
            if (!string.IsNullOrWhiteSpace(key)) uses.Add(new TileAttributeUse(assetTypeId, key.Trim()));
        }

        foreach (var label in MapLibreLayerScope.LabelsOf(scope, tenantDomain))
        {
            Add(label.AssetTypeId, label.TextField);
            Add(label.AssetTypeId, label.RotationField);
        }

        if (TenantLayerScope.For(scope, tenantDomain) is { } tenant)
        {
            foreach (var scheme in tenant.Classifications.Values) Add(scheme.AssetTypeId, scheme.FieldName);
            foreach (var layer in tenant.Layers.Values) Add(layer.LayerId, layer.Style?.RotationField);
            foreach (var rule in tenant.Rules.Values) Add(rule.AssetTypeId, rule.StyleOverride?.RotationField);
        }

        return uses;
    }

    /// <summary>The attributes <paramref name="rules"/>' conditions read — what the tiles of their asset type always carry.</summary>
    public static IReadOnlyCollection<string> RuleKeysOf(IEnumerable<LayerRule>? rules) =>
        (rules ?? []).SelectMany(r => r.Conditions).Select(c => c.Attribute).Where(a => !string.IsNullOrWhiteSpace(a)).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The plan of <paramref name="tenantDomain"/>'s tiles under <paramref name="scope"/> (and <paramref name="extra"/>, an
    /// attribute about to be used): each use whose key <paramref name="ruleKeysOf"/> (an asset type's rule keys) lacks,
    /// canonicalized, the first <paramref name="maxCount"/> requested.
    /// </summary>
    public static MapLibreTilePropertyPlan Plan(
        ProjectLayerScope? scope,
        string? tenantDomain,
        Func<Guid, IReadOnlyCollection<string>> ruleKeysOf,
        TileAttributeUse? extra = null,
        int maxCount = TileRequestedProperties.DefaultMaxCount)
    {
        ArgumentNullException.ThrowIfNull(ruleKeysOf);
        var uses = UsesOf(scope, tenantDomain).AsEnumerable();
        if (extra is { } more && !string.IsNullOrWhiteSpace(more.Key)) uses = uses.Append(more with { Key = more.Key.Trim() });

        var ruleKeys = new Dictionary<Guid, IReadOnlyCollection<string>>();
        IReadOnlyCollection<string> RuleKeys(Guid assetTypeId)
        {
            if (!ruleKeys.TryGetValue(assetTypeId, out var keys)) ruleKeys[assetTypeId] = keys = ruleKeysOf(assetTypeId);
            return keys;
        }

        var canonical = TileRequestedProperties.Canonical(uses.Where(u => !RuleKeys(u.AssetTypeId).Contains(u.Key, StringComparer.Ordinal)).Select(u => u.Key));
        if (canonical.Count == 0) return MapLibreTilePropertyPlan.None;

        var take = Math.Max(0, maxCount);
        return new MapLibreTilePropertyPlan([.. canonical.Take(take)], [.. canonical.Skip(take)]);
    }

    /// <summary>
    /// Whether <paramref name="key"/>, read from <paramref name="assetTypeId"/>'s features of <paramref name="tenantDomain"/>,
    /// is in the tiles under <paramref name="scope"/> — always when a rule of the type reads it or every feature carries it,
    /// else added when it fits the plan with it, else overlay only; <c>null</c> for a blank key.
    /// </summary>
    public static TileAttributeAvailability? AvailabilityOf(
        ProjectLayerScope? scope,
        string? tenantDomain,
        Guid assetTypeId,
        string? key,
        Func<Guid, IReadOnlyCollection<string>> ruleKeysOf,
        int maxCount = TileRequestedProperties.DefaultMaxCount)
    {
        ArgumentNullException.ThrowIfNull(ruleKeysOf);
        if (string.IsNullOrWhiteSpace(key)) return null;

        var trimmed = key.Trim();
        if (TileRequestedProperties.IsReserved(trimmed) || ruleKeysOf(assetTypeId).Contains(trimmed, StringComparer.Ordinal)) return TileAttributeAvailability.InTiles;
        if (!TileRequestedProperties.IsValidKey(trimmed)) return TileAttributeAvailability.OverlayOnly;

        var plan = Plan(scope, tenantDomain, ruleKeysOf, new TileAttributeUse(assetTypeId, trimmed), maxCount);
        return plan.Requested.Contains(trimmed, StringComparer.Ordinal)
            ? TileAttributeAvailability.AddedToTiles
            : TileAttributeAvailability.OverlayOnly;
    }
}
