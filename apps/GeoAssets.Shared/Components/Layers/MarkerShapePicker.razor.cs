using GeoAssets.Core.Models;
using GeoAssets.Shared.Services;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// Picks a point's <see cref="MarkerShape"/> (XD01-509): one radio button per shape (<see cref="MarkerShapes.All"/>, each a
/// small SVG of its outline — <see cref="MarkerShapeOutlines"/> — labelled <c>layerStyle.markerShape.{name}</c>, id
/// <c>{IdPrefix}-shape-{name}</c>) in a radio group <c>{IdPrefix}-shape</c>; the checked one is <see cref="Value"/>, else
/// <see cref="Inherited"/>. With <see cref="AllowInherit"/>, ↺ (<c>{IdPrefix}-shape-inherit</c>) sets it back to
/// <c>null</c> (inherit).
/// </summary>
public partial class MarkerShapePicker
{
    /// <summary>The shape set; <c>null</c> = none (inherited).</summary>
    [Parameter] public MarkerShape? Value { get; set; }

    /// <summary>Raised with the picked shape (<c>null</c> = inherit).</summary>
    [Parameter] public EventCallback<MarkerShape?> ValueChanged { get; set; }

    /// <summary>The shape drawn when <see cref="Value"/> is <c>null</c> (shown checked then).</summary>
    [Parameter] public MarkerShape Inherited { get; set; } = MarkerShape.Circle;

    /// <summary>Whether a set shape can be reset to inherit.</summary>
    [Parameter] public bool AllowInherit { get; set; }

    /// <summary>A unique prefix for the controls' ids.</summary>
    [Parameter, EditorRequired] public string IdPrefix { get; set; } = string.Empty;

    private MarkerShape Shown => Value ?? Inherited;

    private Task Pick(MarkerShape? shape) => ValueChanged.InvokeAsync(shape);
}
