using System.Diagnostics.CodeAnalysis;

namespace GeoAssets.Provider.PMTiles.Remote;

/// <summary>
/// Which URLs a remote PMTiles archive is read from (XD01-549): <c>https://</c> only — or <c>http://</c> on a loopback
/// host (<c>localhost</c>, <c>127.0.0.0/8</c>, <c>::1</c>), which never leaves the machine — without credentials in the URL.
/// </summary>
public static class PMTilesRemoteLocation
{
    /// <summary>Whether <paramref name="value"/> names a remote archive — an absolute <c>http</c> or <c>https</c> URL — rather than a file.</summary>
    public static bool IsRemote(string? value) => TryParse(value, out _);

    /// <summary>
    /// The URL <paramref name="value"/> names, when it is one an archive may be read from; otherwise
    /// <paramref name="problem"/> says why not.
    /// </summary>
    public static bool TryGet(string? value, [NotNullWhen(true)] out Uri? url, out string problem)
    {
        if (!TryParse(value, out url))
        {
            problem = "A remote PMTiles archive is named by an absolute https:// URL.";
            return false;
        }

        return TryValidate(url, out problem);
    }

    /// <summary>Whether an archive may be read from <paramref name="url"/>; otherwise <paramref name="problem"/> says why not.</summary>
    public static bool TryValidate(Uri url, out string problem)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || !(IsScheme(url, Uri.UriSchemeHttps) || (IsScheme(url, Uri.UriSchemeHttp) && url.IsLoopback)))
        {
            problem = "A remote PMTiles archive is read over https:// only (http:// on a loopback host).";
            return false;
        }

        if (!string.IsNullOrEmpty(url.UserInfo))
        {
            problem = "A remote PMTiles archive's URL can't carry credentials.";
            return false;
        }

        problem = string.Empty;
        return true;
    }

    /// <summary><paramref name="url"/> as a message names it: without its query or fragment (a signed URL's signature stays out of logs).</summary>
    public static string Redact(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.IsAbsoluteUri ? url.GetLeftPart(UriPartial.Path) : url.OriginalString;
    }

    private static bool TryParse(string? value, [NotNullWhen(true)] out Uri? url)
    {
        if (!string.IsNullOrWhiteSpace(value)
            && Uri.TryCreate(value.Trim(), UriKind.Absolute, out url)
            && (IsScheme(url, Uri.UriSchemeHttps) || IsScheme(url, Uri.UriSchemeHttp)))
        {
            return true;
        }

        url = null;
        return false;
    }

    private static bool IsScheme(Uri url, string scheme) => string.Equals(url.Scheme, scheme, StringComparison.OrdinalIgnoreCase);
}
