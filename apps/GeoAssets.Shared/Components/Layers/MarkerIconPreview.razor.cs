using GeoAssets.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.Shared.Components.Layers;

/// <summary>
/// Previews a marker icon (XD01-509) under the map's rule (<see cref="MarkerIconOrigins"/>): the image (an
/// <c>&lt;img&gt;</c>, alt <c>layerStyle.iconPreview</c>) when its origin is allowed; otherwise an alert
/// (<c>.marker-icon-refused</c>, <c>layerStyle.iconOriginRefused</c>) naming the origin, and the image is never requested;
/// a hint (<c>layerStyle.iconMissing</c>) without a URL. In <c>{IdPrefix}-icon-preview</c>. A <see cref="Tinted"/> icon
/// (XD01-510) is previewed as its silhouette in <see cref="Color"/> over a light and a dark tile
/// (<c>.marker-icon-preview-tinted</c>, role <c>img</c>, label <c>layerStyle.iconPreviewTinted</c>; a CSS mask,
/// <see cref="TintedIconCss"/>).
/// </summary>
public partial class MarkerIconPreview
{
    /// <summary>The icon URL (absolute, or relative to the page).</summary>
    [Parameter] public string? IconUrl { get; set; }

    /// <summary>A unique prefix for the preview's id.</summary>
    [Parameter, EditorRequired] public string IdPrefix { get; set; } = string.Empty;

    /// <summary>Whether the icon is drawn tinted — a single-color silhouette in <see cref="Color"/> (XD01-510).</summary>
    [Parameter] public bool Tinted { get; set; }

    /// <summary>The color a tinted icon is drawn in (a hex color; anything else draws in the text color).</summary>
    [Parameter] public string? Color { get; set; }

    [Inject] private IServiceProvider Services { get; set; } = null!;

    [Inject] private NavigationManager Navigation { get; set; } = null!;

    private MarkerIconOrigins? _origins;

    // Registered by the hosts; without it only the page's own origin is accepted.
    private MarkerIconOrigins Origins =>
        _origins ??= Services.GetService<MarkerIconOrigins>() ?? new MarkerIconOrigins(new Uri(Navigation.BaseUri), []);

    private Uri? Resolved => Origins.Resolve(IconUrl);

    private string? Source => Resolved?.AbsoluteUri;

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
