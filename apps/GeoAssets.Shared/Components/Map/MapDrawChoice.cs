using GeoAssets.Core.Models.Geometry;

namespace GeoAssets.Shared.Components.Map;

/// <summary>
/// What the map tool bar draws (XD01-687): a feature of the asset type <paramref name="AssetTypeId"/>, whose shape is
/// <paramref name="Geometry"/>, or — <paramref name="AssetTypeId"/> <c>null</c> — a bare shape ("Without type").
/// </summary>
public sealed record MapDrawChoice(Guid? AssetTypeId, GeometryType Geometry);
