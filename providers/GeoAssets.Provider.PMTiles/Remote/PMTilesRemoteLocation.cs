using System.Diagnostics.CodeAnalysis;
using GeoAssets.Core.Providers;

namespace GeoAssets.Provider.PMTiles.Remote;

/// <summary>
/// Which URLs a remote PMTiles archive is read from (XD01-549): <c>https://</c> only — or <c>http://</c> on a loopback
/// host (<c>localhost</c>, <c>127.0.0.0/8</c>, <c>::1</c>), which never leaves the machine — without credentials in the URL.
/// The rules are Core's <see cref="RemoteFileUrl"/> (XD01-588), which the connect form checks a typed URL by too.
/// </summary>
public static class PMTilesRemoteLocation
{
    /// <summary>Whether <paramref name="value"/> names a remote archive — an absolute <c>http</c> or <c>https</c> URL — rather than a file.</summary>
    public static bool IsRemote(string? value) => RemoteFileUrl.IsUrl(value);

    /// <summary>
    /// The URL <paramref name="value"/> names, when it is one an archive may be read from; otherwise
    /// <paramref name="problem"/> says why not.
    /// </summary>
    public static bool TryGet(string? value, [NotNullWhen(true)] out Uri? url, out string problem)
    {
        var found = RemoteFileUrl.Check(value, out var parsed);
        problem = Describe(found);
        url = found == RemoteFileUrlProblem.None ? parsed : null;
        return url is not null;
    }

    /// <summary>Whether an archive may be read from <paramref name="url"/>; otherwise <paramref name="problem"/> says why not.</summary>
    public static bool TryValidate(Uri url, out string problem)
    {
        var found = RemoteFileUrl.Check(url);
        problem = Describe(found);
        return found == RemoteFileUrlProblem.None;
    }

    /// <summary><paramref name="url"/> as a message names it: without its query or fragment (a signed URL's signature stays out of logs).</summary>
    public static string Redact(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.IsAbsoluteUri ? url.GetLeftPart(UriPartial.Path) : url.OriginalString;
    }

    private static string Describe(RemoteFileUrlProblem problem) => problem switch
    {
        RemoteFileUrlProblem.None => string.Empty,
        RemoteFileUrlProblem.NotAUrl => "A remote PMTiles archive is named by an absolute https:// URL.",
        RemoteFileUrlProblem.Credentials => "A remote PMTiles archive's URL can't carry credentials.",
        _ => "A remote PMTiles archive is read over https:// only (http:// on a loopback host).",
    };
}
