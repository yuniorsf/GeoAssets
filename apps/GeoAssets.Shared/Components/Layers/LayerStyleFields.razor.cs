using System.Globalization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.LayerStyle;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// The style drawer's controls for one <see cref="ProjectStyleOverride"/> (XD01-506) — of an asset type or of one rule: the
/// controls its geometry uses (color; fill and opacity for areas; weight and dash for lines and areas; radius and icon for
/// points), offset (and line offset), and fixed or data-driven rotation for points — and, for points, the marker shape
/// (<see cref="MarkerShapePicker"/>, XD01-509) with a preview of its icon (<see cref="MarkerIconPreview"/>) and a switch that
/// tints it with the style's color (<c>{IdPrefix}-icon-tint</c>, XD01-510) — and the Project's own shapes (XD01-511,
/// <see cref="MarkerSymbols"/>). A control shows the override's value,
/// else the inherited one (<see cref="Base"/>); ↺ drops the override of one member. Edits the given override in place and
/// raises <see cref="OnChanged"/>.
/// </summary>
public partial class LayerStyleFields
{
    /// <summary>The override edited in place.</summary>
    [Parameter, EditorRequired] public ProjectStyleOverride Style { get; set; } = null!;

    /// <summary>The inherited style the controls show where the override says nothing.</summary>
    [Parameter, EditorRequired] public LayerLegendSwatch Base { get; set; } = null!;

    /// <summary>The geometry the controls are for; <c>null</c> = any (every control).</summary>
    [Parameter] public GeometryType? Geometry { get; set; }

    /// <summary>The attribute names the rotation attribute picker suggests (free text is accepted too).</summary>
    [Parameter] public IReadOnlyList<string> AttributeKeys { get; set; } = [];

    /// <summary>On a MapLibre map, whether each attribute is in the tiles (XD01-512); <c>null</c> = no marks.</summary>
    [Parameter] public LayerStyleTileAttributes? TileAttributes { get; set; }

    /// <summary>A unique prefix for the controls' ids (labels point at them).</summary>
    [Parameter, EditorRequired] public string IdPrefix { get; set; } = string.Empty;

    /// <summary>Raised after every edit.</summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    /// <summary>The Project's marker shape library the shape picker offers (XD01-511); <c>null</c> = none.</summary>
    [Parameter] public IReadOnlyList<ProjectMarkerSymbol>? MarkerSymbols { get; set; }

    private string? _rotationMode;

    private bool ShowsFill => Geometry is null or GeometryType.Polygon;

    private bool ShowsStroke => Geometry is null or GeometryType.LineString or GeometryType.Polygon;

    private bool ShowsLineOffset => Geometry is null or GeometryType.LineString;

    private bool ShowsPoint => Geometry is null or GeometryType.Point;

    private bool HasOverride => LayerLegendSwatches.Changes(Style);

    // XD01-509: what the shape picker shows checked while the override sets no shape, and the icon the picked shape draws.
    private MarkerShape InheritedMarker => Base.Marker == MarkerShape.Custom ? MarkerShape.Custom : MarkerShapes.Effective(Base.MarkerShape, EffectiveIconUrl);

    // XD01-510: whether the icon is drawn tinted — the override's, else the inherited.
    private bool IconTinted => (Style.IconTint ?? Base.IconTint) == true;

    private string? EffectiveIconUrl => string.IsNullOrWhiteSpace(Style.IconUrl) ? Base.IconUrl : Style.IconUrl;

    private bool ShowsIconPreview =>
        (Style.MarkerShape ?? Base.MarkerShape) == MarkerShape.Icon || !string.IsNullOrWhiteSpace(EffectiveIconUrl);

    private string DashId => LayerStyleDashPresets.IdOf(Style.DashArray);

    private string RotationMode => _rotationMode
        ?? (!string.IsNullOrWhiteSpace(Style.RotationField) ? "field" : Style.RotationAngle is not null ? "fixed" : "none");

    private string Id(string name) => $"{IdPrefix}-{name}";

    private static string Aria(bool value) => value ? "true" : "false";

    private static string Percent(double value) =>
        Math.Round(value * 100).ToString("0", CultureInfo.CurrentCulture);

    private Task Set(Action<ProjectStyleOverride> edit)
    {
        edit(Style);
        return OnChanged.InvokeAsync();
    }

    // XD01-511: a built-in shape (or inherit) drops the Project shape; a Project shape sets both members.
    private Task PickShape(MarkerShape? shape) => Set(s =>
    {
        s.MarkerShape = shape;
        s.MarkerSymbolId = null;
    });

    private Task PickSymbol(Guid symbolId) => Set(s =>
    {
        s.MarkerShape = MarkerShape.Custom;
        s.MarkerSymbolId = symbolId;
    });

    private Task SetRotationMode(string mode)
    {
        _rotationMode = mode;
        return Set(s =>
        {
            var isFixed = string.Equals(mode, "fixed", StringComparison.Ordinal);
            if (!isFixed) s.RotationAngle = null;
            if (!string.Equals(mode, "field", StringComparison.Ordinal)) s.RotationField = null;
            if (isFixed) s.RotationAngle ??= 0;
        });
    }

    private Task ResetAll()
    {
        _rotationMode = null;
        return Set(LayerStyleOverrides.Clear);
    }
}
