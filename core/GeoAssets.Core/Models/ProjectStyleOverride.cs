namespace GeoAssets.Core.Models;

/// <summary>
/// Project-local style override (Project schema v2, XD01-501) laid over a resolved <see cref="Layer"/> style — on a
/// whole layer (<see cref="ProjectLayerOverride.Style"/>) or on one rule (<see cref="ProjectRuleOverride.StyleOverride"/>).
/// Every member is optional: <c>null</c> inherits the underlying <see cref="Layer"/>'s value; a non-null one replaces it.
/// </summary>
public sealed class ProjectStyleOverride
{
    /// <summary>Marker or stroke color (<see cref="Layer.Color"/>).</summary>
    public string? Color { get; set; }

    /// <summary>Fill color (<see cref="Layer.FillColor"/>).</summary>
    public string? FillColor { get; set; }

    /// <summary>Fill opacity, 0–1 (<see cref="Layer.FillOpacity"/>).</summary>
    public double? FillOpacity { get; set; }

    /// <summary>Stroke weight in pixels (<see cref="Layer.Weight"/>).</summary>
    public double? Weight { get; set; }

    /// <summary>Marker radius in pixels (<see cref="Layer.Radius"/>).</summary>
    public double? Radius { get; set; }

    /// <summary>Dash pattern, e.g. <c>"5, 5"</c> (<see cref="Layer.DashArray"/>).</summary>
    public string? DashArray { get; set; }

    /// <summary>Marker icon URL (<see cref="Layer.IconUrl"/>).</summary>
    public string? IconUrl { get; set; }

    /// <summary>The shape points are drawn as (<see cref="Layer.MarkerShape"/>, XD01-509); <see cref="Models.MarkerShape.Icon"/>
    /// draws the resolved <see cref="IconUrl"/>.</summary>
    public MarkerShape? MarkerShape { get; set; }

    /// <summary>The Project shape drawn when <see cref="MarkerShape"/> is <see cref="Models.MarkerShape.Custom"/> (XD01-511):
    /// a <see cref="ProjectMarkerSymbol.Id"/> of the scope's <see cref="ProjectLayerScope.MarkerSymbols"/>; a missing one is a
    /// circle. Overridden together with <see cref="MarkerShape"/> (ignored while it is <c>null</c>).</summary>
    public Guid? MarkerSymbolId { get; set; }

    /// <summary>Whether the resolved icon is drawn as a single-color silhouette in the style's color
    /// (<see cref="Layer.IconTint"/>, XD01-510).</summary>
    public bool? IconTint { get; set; }

    /// <summary>Horizontal symbol offset in pixels (positive = right).</summary>
    public double? OffsetX { get; set; }

    /// <summary>Vertical symbol offset in pixels (positive = down).</summary>
    public double? OffsetY { get; set; }

    /// <summary>Line offset in pixels, perpendicular to the line's direction (MapLibre's <c>line-offset</c>).</summary>
    public double? LineOffset { get; set; }

    /// <summary>Fixed symbol rotation in degrees, clockwise. <see cref="RotationField"/> wins when both are set.</summary>
    public double? RotationAngle { get; set; }

    /// <summary>Feature attribute holding each feature's rotation in degrees (data-driven rotation).</summary>
    public string? RotationField { get; set; }
}
