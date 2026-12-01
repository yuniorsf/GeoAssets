using GeoAssets.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// Previews a marker icon (XD01-509) under the map's rule (<see cref="MarkerIconOrigins"/>): the image (an
/// <c>&lt;img&gt;</c>, alt <c>layerStyle.iconPreview</c>) when its origin is allowed; otherwise an alert
/// (<c>.marker-icon-refused</c>, <c>layerStyle.iconOriginRefused</c>) naming the origin, and the image is never requested;
/// a hint (<c>layerStyle.iconMissing</c>) without a URL. In <c>{IdPrefix}-icon-preview</c>.
/// </summary>
public partial class MarkerIconPreview
{
    /// <summary>The icon URL (absolute, or relative to the page).</summary>
    [Parameter] public string? IconUrl { get; set; }

    /// <summary>A unique prefix for the preview's id.</summary>
    [Parameter, EditorRequired] public string IdPrefix { get; set; } = string.Empty;

    [Inject] private IServiceProvider Services { get; set; } = null!;

    [Inject] private NavigationManager Navigation { get; set; } = null!;

    private MarkerIconOrigins? _origins;

    // Registered by the hosts; without it only the page's own origin is accepted.
    private MarkerIconOrigins Origins =>
        _origins ??= Services.GetService<MarkerIconOrigins>() ?? new MarkerIconOrigins(new Uri(Navigation.BaseUri), []);

    private string? Source => Origins.Resolve(IconUrl)?.AbsoluteUri;

    private string RefusedOrigin
    {
        get
        {
            var text = IconUrl?.Trim() ?? string.Empty;
            return Uri.TryCreate(new Uri(Navigation.BaseUri), text, out var url) && url.IsAbsoluteUri
                ? url.GetLeftPart(UriPartial.Authority)
                : text;
        }
    }
}
