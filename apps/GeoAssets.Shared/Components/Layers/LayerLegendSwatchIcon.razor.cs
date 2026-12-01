using GeoAssets.Shared.Services.LayerLegend;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// A live SVG preview of a legend row's effective style (XD01-504): a point, line or area drawn with its color, fill, weight,
/// dash and opacity, moved by its offset and turned by its fixed rotation (<see cref="LayerLegendSwatchSvg"/>). Decorative —
/// the row names what it shows.
/// </summary>
public partial class LayerLegendSwatchIcon
{
    /// <summary>The style to preview.</summary>
    [Parameter, EditorRequired] public LayerLegendSwatch Swatch { get; set; } = null!;
}
