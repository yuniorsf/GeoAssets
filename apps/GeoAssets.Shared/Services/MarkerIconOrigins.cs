using GeoAssets.Identity.Authentication;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;

namespace GeoAssets.Shared.Services;

/// <summary>
/// Where a point's marker icon (<c>MarkerShape.Icon</c>, XD01-509) may come from — the rule both map modes follow, which
/// the legend and the style drawer apply too: an absolute or page-relative http(s) URL of the page's origin, the gateway's
/// (<c>GeoAssetsServer:BaseUrl</c>) or one of <see cref="MapLibreOptions.IconOrigins"/>, exactly. Any other icon is never
/// requested (drawn as a circle).
/// </summary>
public sealed class MarkerIconOrigins
{
    private readonly Uri _pageBase;
    private readonly HashSet<string> _origins;

    /// <param name="pageBase">The page's base URI (relative icon URLs resolve against it; its origin is allowed).</param>
    /// <param name="origins">The other allowed origins (the gateway's, <see cref="MapLibreOptions.IconOrigins"/>).</param>
    public MarkerIconOrigins(Uri pageBase, IEnumerable<string> origins)
    {
        ArgumentNullException.ThrowIfNull(pageBase);
        ArgumentNullException.ThrowIfNull(origins);
        _pageBase = pageBase;
        _origins = new HashSet<string>(MapLibreOptions.IconOriginsOf([pageBase.GetLeftPart(UriPartial.Authority), .. origins], out _), StringComparer.Ordinal);
    }

    /// <summary>The page's, the gateway's (<paramref name="routes"/>, when registered) and <paramref name="options"/>' icon origins.</summary>
    public MarkerIconOrigins(NavigationManager navigation, IOptions<MapInteropOptions> options, ApiScopeRoutes? routes = null)
        : this(new Uri((navigation ?? throw new ArgumentNullException(nameof(navigation))).BaseUri), OriginsOf(options, routes))
    {
    }

    /// <summary>The origins icons may come from, <c>scheme://host[:port]</c>.</summary>
    public IReadOnlyCollection<string> Origins => _origins;

    /// <summary>Whether the icon <paramref name="iconUrl"/> may be requested: <see cref="Resolve"/> gives it.</summary>
    public bool IsAllowed(string? iconUrl) => Resolve(iconUrl) is not null;

    /// <summary><paramref name="iconUrl"/> resolved against the page when it may be requested; <c>null</c> otherwise.</summary>
    public Uri? Resolve(string? iconUrl)
    {
        if (string.IsNullOrWhiteSpace(iconUrl) || !Uri.TryCreate(_pageBase, iconUrl.Trim(), out var url)) return null;
        if (url.Scheme is not ("http" or "https")) return null;
        return _origins.Contains(url.GetLeftPart(UriPartial.Authority)) ? url : null;
    }

    private static IEnumerable<string> OriginsOf(IOptions<MapInteropOptions> options, ApiScopeRoutes? routes)
    {
        ArgumentNullException.ThrowIfNull(options);
        var configured = options.Value.MapLibre?.IconOrigins ?? [];
        return routes?.BaseUrl is { IsAbsoluteUri: true } gateway ? [gateway.GetLeftPart(UriPartial.Authority), .. configured] : configured;
    }
}
