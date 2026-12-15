using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;

namespace GeoAssets.Shared.Components.Map;

/// <summary>
/// The groups of the map tool bar's Draw menu (XD01-687), in display order: the recently drawn types, the types by the
/// shape they draw, the types without a fixed shape (shown disabled) and the bare shapes ("Without type").
/// </summary>
public sealed record MapDrawMenu(
    IReadOnlyList<AssetType> Recent,
    IReadOnlyList<AssetType> Points,
    IReadOnlyList<AssetType> Lines,
    IReadOnlyList<AssetType> Polygons,
    IReadOnlyList<AssetType> AnyGeometry,
    IReadOnlyList<GeometryType> WithoutType)
{
    /// <summary>Whether no group holds anything.</summary>
    public bool IsEmpty =>
        Recent.Count == 0 && Points.Count == 0 && Lines.Count == 0 && Polygons.Count == 0 && AnyGeometry.Count == 0 && WithoutType.Count == 0;
}
