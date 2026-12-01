using GeoAssets.Core.Providers;
using GeoAssets.Identity.Authentication;

namespace GeoAssets.Shared.Services;

/// <summary>
/// <see cref="MapRenderMode.MapLibre"/>'s settings (XD01-435), <c>appsettings.json → "MapInterop:MapLibre"</c>.
/// <para>
/// <b>What the MapLibre mode does not do as the Leaflet modes do</b> — each degrades explicitly (a one-time
/// <c>console.warn</c> naming the call) and never throws:
/// <list type="bullet">
///   <item><c>AddWmsLayerAsync</c> requests EPSG:3857 tiles (<c>{bbox-epsg-3857}</c>), the only grid MapLibre draws — this
///   app's own WMS answers that grid too, with the caller's token asked of <c>GetTileAccessFromJs</c> as in the Leaflet
///   modes; a WMS layer with a tenant domain (a distributor silo's) is not drawn.</item>
///   <item>A resolved style's <c>IconUrl</c> is drawn as the circle of its color (no sprite or image is loaded).</item>
///   <item>Feature states and the highlight change color, opacity and width only, as in WebGL mode.</item>
///   <item>Reference layers draw no labels (the style has no glyphs).</item>
///   <item>Editing is terra-draw's select mode, started by a double-click on a feature the providers rendered; a
///   double-click on a tile-only one selects it and edits its GeoJSON overlay once that arrives (XD01-436) — never the
///   tile's clipped geometry. A multi-geometry is not editable.</item>
///   <item>An offline vector map pack (<see cref="Core.Interfaces.ILocalVectorTileProvider"/>, XD01-460) is drawn from its
///   tiles, read on the device through the <c>geoassets-pack://</c> protocol: its features are shown, not clicked, hovered,
///   selected or snapped to. An offline raster pack is a basemap under every other layer, as in the Leaflet modes.</item>
///   <item>On a touch screen a feature's context menu opens on a long press only where the platform fires
///   <c>contextmenu</c> for one (Android) — unless <see cref="LongPressContextMenu"/> is on (MAUI turns it on).</item>
/// </list>
/// The kernel's own provider entry is drawn by <see cref="Rendering.HybridLodMapLayerRenderer"/> (XD01-436): from its
/// tiles, with only the selected and just-written features as GeoJSON over tile copies hidden by id — no feature is
/// drawn twice. Another provider's features are drawn over the tiles as before.
/// Zooms cross the contract in Leaflet's 256 px scale (MapLibre's zoom + 1), so the initial zoom, <c>SetViewAsync</c>,
/// zoom ranges and the zoom reported to <c>OnViewportChangedFromJs</c> mean the same ground resolution in every mode.
/// </para>
/// </summary>
public sealed class MapLibreOptions
{
    /// <summary>The kernel style path under <see cref="ApiScopeRoutes.BaseUrl"/> (the gateway).</summary>
    public const string DefaultStyleUrl = "tiles/style.json";

    /// <summary>
    /// The MapLibre style of the kernel's tiles. Relative (the default, <see cref="DefaultStyleUrl"/>) = under the
    /// gateway's <c>GeoAssetsServer:BaseUrl</c>; an absolute http(s) URL is used as it is. Every request under this URL's
    /// directory (the style and its tiles) carries the bearer token <c>MapContainer.GetTileAccessFromJs</c> answers for it.
    /// </summary>
    public string StyleUrl { get; set; } = DefaultStyleUrl;

    /// <summary>
    /// How often an open map re-reads <see cref="StyleUrl"/> to follow the tiles' <c>{v}</c> (another user's writes);
    /// <see cref="TimeSpan.Zero"/> = only after this client's own writes. Defaults to 1 minute.
    /// </summary>
    public TimeSpan StyleRefreshInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How long after this client's last write (a feature added, updated or deleted, or the collection changed) the style
    /// is re-read — writes within this delay are one re-read, which lands after the server committed them. Defaults to
    /// 1.5 seconds.
    /// </summary>
    public TimeSpan WriteRefreshDelay { get; set; } = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// <see cref="StyleUrl"/> made absolute against <paramref name="gatewayBaseUrl"/> unless it is an absolute http(s) URL
    /// already; left as it is (for the page's base URI to resolve) when there is no gateway. A blank value is
    /// <see cref="DefaultStyleUrl"/>.
    /// </summary>
    public static string ResolveStyleUrl(string? styleUrl, Uri? gatewayBaseUrl)
    {
        var url = string.IsNullOrWhiteSpace(styleUrl) ? DefaultStyleUrl : styleUrl.Trim();
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
            return absolute.AbsoluteUri;

        if (gatewayBaseUrl is null)
            return url;

        // "./" keeps anything that parses as another scheme (javascript:, file:, //host) a path under the gateway.
        var root = gatewayBaseUrl.AbsoluteUri.EndsWith('/') ? gatewayBaseUrl : new Uri(gatewayBaseUrl.AbsoluteUri + "/");
        return new Uri(root, "./" + url.TrimStart('/')).AbsoluteUri;
    }

    /// <summary>The gateway's per-silo path prefix (XD01-483): a silo's tiles are under <c>{gateway}/silos/{tenantDomain}/</c>.</summary>
    public const string SilosPath = "silos/";

    /// <summary>
    /// The tile style of the distributor silo <paramref name="tenantDomain"/> (XD01-484) under the gateway:
    /// <c>{gateway}/silos/{tenantDomain}/</c> followed by <see cref="StyleUrl"/>'s path under the gateway when it is one
    /// (relative, or absolute under <paramref name="gatewayBaseUrl"/> — its <c>?layers=</c> kept), else by
    /// <see cref="DefaultStyleUrl"/>. Null without a gateway or for a domain that is not a host name
    /// (<see cref="TenantDomain.IsValid"/>): a silo's tiles are only ever addressed on the gateway.
    /// </summary>
    public static string? ResolveSiloStyleUrl(string? styleUrl, Uri? gatewayBaseUrl, string? tenantDomain)
    {
        if (gatewayBaseUrl is null || !gatewayBaseUrl.IsAbsoluteUri || !TenantDomain.IsValid(tenantDomain)) return null;

        var root = gatewayBaseUrl.AbsoluteUri.EndsWith('/') ? gatewayBaseUrl : new Uri(gatewayBaseUrl.AbsoluteUri + "/");
        var kernel = new Uri(ResolveStyleUrl(styleUrl, root));
        var path = root.IsBaseOf(kernel) ? root.MakeRelativeUri(kernel).OriginalString : DefaultStyleUrl;
        return new Uri(root, "./" + SilosPath + tenantDomain + "/" + path.TrimStart('/')).AbsoluteUri;
    }

    /// <summary>
    /// Where MapLibre GL JS (its CSP build, <c>maplibre-gl-csp.js</c> with its worker), its stylesheet, terra-draw and its
    /// adapter are loaded from (XD01-460): a URL (relative = under the page's base URI) under which each sits at its
    /// unpkg path, e.g. <c>maplibre-gl@5.24.0/dist/maplibre-gl-csp.js</c> — the same pinned versions and SRI hashes as
    /// the CDN's. <c>null</c> (the default, the Web) = the pinned unpkg URLs. MAUI points it at the copies it bundles, so
    /// the map starts offline and the page needs no script origin.
    /// </summary>
    public string? LibraryBaseUrl { get; set; }

    /// <summary>
    /// Whether a long press (500 ms, a finger held within 10 px) on a feature opens its context menu, as a right-click
    /// does (XD01-460) — for WebViews that fire no <c>contextmenu</c> for one (iOS, Mac Catalyst); the platform's own is
    /// used where it fires one, never both. Off by default (the Web); MAUI turns it on.
    /// </summary>
    public bool LongPressContextMenu { get; set; }

    /// <summary>
    /// Whether <c>geoassets.maplibre.js</c> is imported at <c>?v=</c> its content hash
    /// (<see cref="MapInteropService.MapLibreModuleSpecifier"/>, XD01-487), so a browser that cached a previous build's
    /// module fetches the new one on the first load after a deploy. On by default (the Web). MAUI turns it off: its
    /// BlazorWebView serves no file at a URL with a query string, and its files come with the app.
    /// </summary>
    public bool VersionedModuleUrl { get; set; } = true;

    /// <summary>
    /// The origins (exact <c>scheme://host[:port]</c>, no wildcard) a point's marker icon (<c>MarkerShape.Icon</c>,
    /// XD01-509) may be fetched from besides the page's own and the gateway's (<c>GeoAssetsServer:BaseUrl</c>) — in every
    /// render mode: an icon from any other origin is never requested and is drawn as a circle (with one console warning per
    /// origin). An entry may hold several origins separated by spaces or commas (so a container can set them through one
    /// variable, <c>GEOASSETS_MAP_ICON_ORIGINS</c>); an entry that is not an origin is ignored, with a warning. Empty by
    /// default. A listed origin must answer the icon with CORS headers (MapLibre fetches it) and, on MAUI, is added to the
    /// host page's <c>img-src</c> and <c>connect-src</c> (<c>MapLibreHostPage</c>).
    /// </summary>
    public IList<string> IconOrigins { get; } = [];

    private static readonly char[] OriginSeparators = [' ', ',', ';', '\t', '\r', '\n'];

    /// <summary>
    /// The origins of <paramref name="configured"/> (<see cref="IconOrigins"/>), each split on spaces and commas, as
    /// <c>scheme://host[:port]</c> (lower case, the default port left out), in order, once each; what isn't one goes to
    /// <paramref name="invalid"/>.
    /// </summary>
    public static IReadOnlyList<string> IconOriginsOf(IEnumerable<string?>? configured, out IReadOnlyList<string> invalid)
    {
        var origins = new List<string>();
        var rejected = new List<string>();
        foreach (var entry in configured ?? [])
        {
            foreach (var part in (entry ?? string.Empty).Split(OriginSeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!TryNormalizeOrigin(part, out var origin)) rejected.Add(part);
                else if (!origins.Contains(origin, StringComparer.Ordinal)) origins.Add(origin);
            }
        }

        invalid = rejected;
        return origins;
    }

    /// <summary>
    /// <paramref name="value"/> as an origin, <c>scheme://host[:port]</c>: an absolute http(s) URL with no user info, path
    /// (but <c>/</c>), query, fragment or wildcard.
    /// </summary>
    public static bool TryNormalizeOrigin(string? value, out string origin)
    {
        origin = string.Empty;
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Contains('*', StringComparison.Ordinal)) return false;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return false;
        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || !string.Equals(uri.AbsolutePath, "/", StringComparison.Ordinal)) return false;
        if (text.EndsWith('?') || text.EndsWith('#')) return false;

        origin = uri.GetLeftPart(UriPartial.Authority);
        return true;
    }

    /// <summary>Throws when an interval is negative.</summary>
    public static void EnsureValid(MapLibreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.StyleRefreshInterval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), options.StyleRefreshInterval,
                "MapInterop:MapLibre:StyleRefreshInterval must not be negative.");
        if (options.WriteRefreshDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), options.WriteRefreshDelay,
                "MapInterop:MapLibre:WriteRefreshDelay must not be negative.");
    }
}
