using System.Diagnostics.CodeAnalysis;

namespace GeoAssets.Core.Providers;

/// <summary>
/// Which URLs a provider reads a file from in place, over the network (XD01-549, shared since XD01-588 by the connect
/// form and the <c>pmtiles</c> reader): <c>https://</c> only — or <c>http://</c> on a loopback host (<c>localhost</c>,
/// <c>127.0.0.0/8</c>, <c>::1</c>), which never leaves the machine — without credentials in the URL.
/// </summary>
public static class RemoteFileUrl
{
    /// <summary>Whether <paramref name="value"/> names a remote file — an absolute <c>http</c> or <c>https</c> URL — rather than a local one.</summary>
    public static bool IsUrl(string? value) => TryParse(value, out _);

    /// <summary>
    /// What keeps <paramref name="value"/> from naming a file that may be read in place — <see cref="RemoteFileUrlProblem.None"/>
    /// with its <paramref name="url"/> when nothing does. <paramref name="url"/> is <see langword="null"/> only for
    /// <see cref="RemoteFileUrlProblem.NotAUrl"/>.
    /// </summary>
    public static RemoteFileUrlProblem Check(string? value, out Uri? url) =>
        TryParse(value, out url) ? Check(url) : RemoteFileUrlProblem.NotAUrl;

    /// <summary>What keeps a file from being read in place from <paramref name="url"/>, if anything.</summary>
    public static RemoteFileUrlProblem Check(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || !(IsScheme(url, Uri.UriSchemeHttps) || (IsScheme(url, Uri.UriSchemeHttp) && url.IsLoopback)))
            return RemoteFileUrlProblem.NotSecure;

        return string.IsNullOrEmpty(url.UserInfo) ? RemoteFileUrlProblem.None : RemoteFileUrlProblem.Credentials;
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
