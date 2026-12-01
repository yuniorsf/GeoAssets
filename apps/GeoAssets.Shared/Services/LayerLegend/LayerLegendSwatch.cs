using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;

namespace GeoAssets.Shared.Services.LayerLegend;

/// <summary>
/// The effective style a legend row previews (XD01-504): the layer's style with the Project scope's overrides laid over it,
/// in the order the map applies them (asset type's <see cref="Core.Models.ProjectLayerOverride.Style"/>, then the rule's
/// <see cref="Core.Models.ProjectRuleOverride.StyleOverride"/>, then a classification class's color).
/// </summary>
/// <param name="Geometry">The shape to preview; <c>null</c> = any geometry (previewed as an area).</param>
/// <param name="Color">Marker or stroke color.</param>
/// <param name="FillColor">Fill color.</param>
/// <param name="FillOpacity">Fill opacity, 0–1.</param>
/// <param name="Weight">Stroke weight in pixels.</param>
/// <param name="Radius">Marker radius in pixels.</param>
/// <param name="DashArray">Dash pattern; <c>null</c> = solid.</param>
/// <param name="IconUrl">Marker icon URL; <c>null</c> = none.</param>
/// <param name="OffsetX">Horizontal symbol offset in pixels.</param>
/// <param name="OffsetY">Vertical symbol offset in pixels.</param>
/// <param name="LineOffset">Perpendicular line offset in pixels.</param>
/// <param name="RotationAngle">Fixed rotation in degrees, clockwise.</param>
/// <param name="RotationField">The attribute a data-driven rotation reads; <c>null</c> = none.</param>
/// <param name="MarkerShape">The point marker's shape (XD01-509); <c>null</c> = none set (<see cref="Marker"/>).</param>
/// <param name="IconTint">Whether the icon is drawn as a silhouette in the swatch's color (XD01-510); <c>null</c> = not set
/// (untinted, <see cref="Tinted"/>).</param>
/// <param name="MarkerOutline">With <see cref="Core.Models.MarkerShape.Custom"/> (XD01-511), the Project shape's normalized
/// outline (<see cref="ProjectMarkerSymbol.Outline"/>); <c>null</c> = the library lacks it (a circle).</param>
/// <param name="MarkerSymbolId">With <see cref="Core.Models.MarkerShape.Custom"/> (XD01-511), the Project shape's id.</param>
public sealed record LayerLegendSwatch(
    GeometryType? Geometry,
    string Color,
    string FillColor,
    double FillOpacity,
    double Weight,
    double Radius,
    string? DashArray,
    string? IconUrl,
    double? OffsetX = null,
    double? OffsetY = null,
    double? LineOffset = null,
    double? RotationAngle = null,
    string? RotationField = null,
    MarkerShape? MarkerShape = null,
    bool? IconTint = null,
    string? MarkerOutline = null,
    Guid? MarkerSymbolId = null)
{
    /// <summary>The shape a point is drawn as: <see cref="MarkerShapes.Effective"/> of <see cref="MarkerShape"/> and
    /// <see cref="IconUrl"/> (XD01-509) — a Project shape without its <see cref="MarkerOutline"/> a circle (XD01-511).</summary>
    public MarkerShape Marker => MarkerShapes.Effective(MarkerShape, IconUrl) is var marker && marker == Core.Models.MarkerShape.Custom && MarkerOutline is null
        ? Core.Models.MarkerShape.Circle
        : marker;

    /// <summary>Whether a drawn icon is tinted: <see cref="IconTint"/> set to <c>true</c> (XD01-510).</summary>
    public bool Tinted => IconTint == true;

    /// <summary>Whether the symbol is offset (an offset or line offset other than zero).</summary>
    public bool HasOffset => (OffsetX is { } x && x != 0) || (OffsetY is { } y && y != 0) || (LineOffset is { } l && l != 0);

    /// <summary>Whether the symbol is rotated (a non-zero angle or a rotation attribute).</summary>
    public bool HasRotation => (RotationAngle is { } a && a != 0) || !string.IsNullOrWhiteSpace(RotationField);
}
