using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;

namespace GeoAssets.Shared.Components.Map;

/// <summary>
/// The asset types the map tool bar's Draw menu offers (XD01-687, from <c>DrawToolbar</c>, XD01-117/119): how they are
/// searched and grouped, the style a new feature of one would get and the snap targets of a type-first draw. Pure, so it is
/// unit-testable without rendering.
/// </summary>
public static class MapDrawTypes
{
    /// <summary>How many recently drawn types the Draw menu lists.</summary>
    public const int MaxRecent = 5;

    private static readonly GeometryType[] DrawableShapes = [GeometryType.Point, GeometryType.LineString, GeometryType.Polygon];

    /// <summary>
    /// Case-insensitive substring match on <see cref="AssetType.Name"/>, alphabetically sorted.
    /// </summary>
    public static IReadOnlyList<AssetType> FilterAndSort(IReadOnlyList<AssetType> types, string search) =>
        [.. types
            .Where(t => string.IsNullOrWhiteSpace(search) || t.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Resolves the style a newly drawn feature of <paramref name="type"/> would get, via the same
    /// tiered resolution <see cref="LayerResolver"/> applies to real features. Tier 1 (a per-feature
    /// <c>LayerId</c> override) never applies pre-draw, so a bare placeholder feature carrying only
    /// <paramref name="type"/>'s id is enough to exercise tiers 2 (matching <c>LayerRule</c>) and 3
    /// (<see cref="AssetType.DefaultLayerId"/>).
    /// </summary>
    public static Layer? ResolveStyle(AssetType type, IReadOnlyList<Layer> layers, IReadOnlyList<LayerRule> layerRules)
    {
        ArgumentNullException.ThrowIfNull(type);
        var placeholder = new GeoFeature { Properties = { AssetTypeId = type.Id.ToString() } };
        return LayerResolver.Resolve(placeholder, type, layers, layerRules);
    }

    /// <summary>
    /// Resolves which AssetTypeIds are valid snap targets for a type-first draw of <paramref name="geometry"/>
    /// (XD01-119) — <c>null</c> means "unscoped/global", a (possibly empty) list means "restrict snapping to exactly
    /// these types": drawing a Point-type asset scopes snapping to LineString-type layers only (e.g. a Pole snaps onto
    /// Wire, not onto an unrelated Polygon); drawing a LineString or Polygon-type asset leaves snapping unscoped.
    /// </summary>
    public static IReadOnlyCollection<string>? ResolveSnapScope(GeometryType geometry, IReadOnlyList<AssetType> types) =>
        geometry != GeometryType.Point
            ? null
            : types
                .Where(t => t.AllowedGeometryType == GeometryType.LineString)
                .Select(t => t.Id.ToString())
                .ToList();

    /// <summary>Whether the map can draw <paramref name="geometry"/> (a point, a line or a polygon).</summary>
    public static bool IsDrawable(GeometryType? geometry) => geometry is { } shape && DrawableShapes.Contains(shape);

    /// <summary>
    /// The Draw menu for <paramref name="search"/>: the recently drawn types that still exist and draw a fixed shape
    /// (<paramref name="recentTypeIds"/>' order, at most <see cref="MaxRecent"/>), the types by the shape they draw
    /// (alphabetical), the types without a drawable shape (shown disabled) and the bare shapes whose name matches —
    /// all three when <paramref name="search"/> is blank. Every group is filtered by <paramref name="search"/>; a recent
    /// type is listed in its shape's group as well.
    /// </summary>
    public static MapDrawMenu BuildMenu(IReadOnlyList<AssetType> types, IReadOnlyList<Guid> recentTypeIds, string search)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(recentTypeIds);
        search ??= string.Empty;

        var filtered = FilterAndSort(types, search);
        var drawable = filtered.Where(t => IsDrawable(t.AllowedGeometryType)).ToDictionary(t => t.Id);
        var recent = recentTypeIds
            .Distinct()
            .Select(id => drawable.GetValueOrDefault(id))
            .OfType<AssetType>()
            .Take(MaxRecent)
            .ToList();

        IReadOnlyList<GeometryType> withoutType = string.IsNullOrWhiteSpace(search)
            ? [.. DrawableShapes]
            : [.. DrawableShapes.Where(g => g.ToString().Contains(search.Trim(), StringComparison.OrdinalIgnoreCase))];

        return new MapDrawMenu(
            recent,
            [.. filtered.Where(t => t.AllowedGeometryType == GeometryType.Point)],
            [.. filtered.Where(t => t.AllowedGeometryType == GeometryType.LineString)],
            [.. filtered.Where(t => t.AllowedGeometryType == GeometryType.Polygon)],
            [.. filtered.Where(t => !IsDrawable(t.AllowedGeometryType))],
            withoutType);
    }
}
