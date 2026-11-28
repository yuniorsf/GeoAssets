namespace GeoAssets.Server.Tiles;

/// <summary>The base URL <c>style.json</c> writes its tile URLs under (XD01-434; the forwarded prefix's trust XD01-483).</summary>
internal static class TilePublicBaseUrl
{
    /// <summary>
    /// The origin a client reaches this host at: the gateway's <c>X-Forwarded-Proto</c>/<c>Host</c> (it overwrites whatever
    /// a caller sent) when present — under its <c>X-Forwarded-Prefix</c> only when <paramref name="trust"/> trusts the
    /// request's peer (XD01-483) — else the request's own scheme, host and path base.
    /// </summary>
    public static string Of(HttpRequest request, ForwardedPrefixTrust trust)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(trust);

        var headers = request.Headers;
        var proto = First(headers["X-Forwarded-Proto"]);
        var host = First(headers["X-Forwarded-Host"]);
        if (proto is "http" or "https" && host is not null
            && Uri.TryCreate($"{proto}://{host}", UriKind.Absolute, out var origin) && string.Equals(origin.PathAndQuery, "/", StringComparison.Ordinal))
        {
            var prefix = trust.Trusts(request.HttpContext.Connection.RemoteIpAddress) && First(headers["X-Forwarded-Prefix"]) is { } p && p.StartsWith('/')
                ? p.TrimEnd('/')
                : string.Empty;
            return origin.GetLeftPart(UriPartial.Authority) + (prefix.Length == 0 ? string.Empty : new PathString(prefix).ToUriComponent());
        }

        return $"{request.Scheme}://{request.Host.ToUriComponent()}{request.PathBase.ToUriComponent()}";
    }

    private static string? First(Microsoft.Extensions.Primitives.StringValues values)
    {
        var value = values.ToString();
        if (value.Length == 0) return null;

        var comma = value.IndexOf(',', StringComparison.Ordinal);
        return (comma < 0 ? value : value[..comma]).Trim();
    }
}
