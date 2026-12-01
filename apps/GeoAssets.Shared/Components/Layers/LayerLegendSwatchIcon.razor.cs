using GeoAssets.Core.Models;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.LayerLegend;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// A live SVG preview of a legend row's effective style (XD01-504): a point, line or area drawn with its color, fill, weight,
/// dash and opacity, moved by its offset and turned by its fixed rotation (<see cref="LayerLegendSwatchSvg"/>). A point is
/// drawn as its marker shape (XD01-509), or as its icon — an <c>&lt;img&gt;</c> — when the icon's origin is one the map
/// accepts (<see cref="MarkerIconOrigins"/>; a circle otherwise, as on the map) — a tinted icon (XD01-510,
/// <see cref="LayerLegendSwatch.Tinted"/>) as its silhouette in the swatch's color (<c>.legend-swatch-tinted</c>, a CSS
/// mask, <see cref="TintedIconCss"/>). Decorative — the row names what it shows.
/// </summary>
public partial class LayerLegendSwatchIcon
{
    /// <summary>The style to preview.</summary>
    [Parameter, EditorRequired] public LayerLegendSwatch Swatch { get; set; } = null!;

    [Inject] private IServiceProvider Services { get; set; } = null!;

    [Inject] private NavigationManager Navigation { get; set; } = null!;

    private MarkerIconOrigins? _iconOrigins;

    // Registered by the hosts; without it (a page that registers no map) only the page's own origin is accepted.
    private MarkerIconOrigins IconOrigins =>
        _iconOrigins ??= Services.GetService<MarkerIconOrigins>() ?? new MarkerIconOrigins(new Uri(Navigation.BaseUri), []);

    private MarkerShape Marker => LayerLegendSwatchSvg.PointMarker(Swatch, IconOrigins.IsAllowed);

    private Uri? IconUri => IconOrigins.Resolve(Swatch.IconUrl);

    private string? IconSource => IconUri?.AbsoluteUri;
}
