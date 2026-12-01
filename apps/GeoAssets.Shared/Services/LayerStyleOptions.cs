namespace GeoAssets.Shared.Services;

/// <summary>
/// A resolved <see cref="GeoAssets.Core.Models.Layer"/>'s style fields, shaped for the <c>geoassets.js</c> render path
/// (camelCase JSON via the default JS interop serializer, same as <see cref="GeoAssets.Shared.Interfaces.TileLayerOptions"/>).
/// The members after <see cref="IconUrl"/> carry an open Project's layer scope (XD01-503,
/// <see cref="LayerScope.ProjectLayerScopeStyles"/>): <see cref="Hidden"/> features are not drawn, non-<see cref="Interactive"/> ones
/// are drawn but ignore clicks, hover and selection, and an icon marker is shifted by <see cref="OffsetX"/>/
/// <see cref="OffsetY"/> pixels and turned by <see cref="Rotation"/> degrees clockwise. <see cref="MarkerShape"/> (XD01-509)
/// is the shape a point is drawn as — resolved as <see cref="Core.Models.MarkerShapes"/> resolves it, <c>null</c> = none
/// set (an <see cref="IconUrl"/> then draws the icon, else a circle); the shape and the icon are offset and turned alike.
/// <see cref="IconTint"/> (XD01-510) draws the icon as a single-color silhouette in the style's color, resolved as
/// <see cref="Core.Models.MarkerShapes.TintOf"/> resolves it (<c>false</c> = its own colors). A Project shape (XD01-511,
/// <see cref="Core.Models.MarkerShape.Custom"/>) comes with its <see cref="MarkerOutline"/> (the normalized outline,
/// <see cref="Core.Models.ProjectMarkerSymbol.Outline"/>), <see cref="MarkerSymbolVersion"/> (its image's version) and
/// <see cref="MarkerAnchor"/> (<c>bottom</c>, else <c>null</c> = its centre); a shape the Project lacks resolves to a circle.
/// </summary>
public sealed record LayerStyleOptions(
    string Color,
    double Weight,
    double Radius,
    string FillColor,
    double FillOpacity,
    string? DashArray,
    string? IconUrl,
    bool Hidden = false,
    bool Interactive = true,
    double? OffsetX = null,
    double? OffsetY = null,
    double? Rotation = null,
    GeoAssets.Core.Models.MarkerShape? MarkerShape = null,
    bool IconTint = false,
    string? MarkerOutline = null,
    string? MarkerSymbolVersion = null,
    string? MarkerAnchor = null);
