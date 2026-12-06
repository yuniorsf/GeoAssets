namespace GeoAssets.Core.Providers;

/// <summary>Why a file can't be read in place from a URL (<see cref="RemoteFileUrl.Check(string?, out Uri?)"/>, XD01-588).</summary>
public enum RemoteFileUrlProblem
{
    /// <summary>It can.</summary>
    None,

    /// <summary>The value is not an absolute <c>http</c> or <c>https</c> URL.</summary>
    NotAUrl,

    /// <summary>The URL is <c>http://</c> to a host other than a loopback one (or another scheme): only <c>https://</c> is read.</summary>
    NotSecure,

    /// <summary>The URL carries credentials (<c>user:password@</c>).</summary>
    Credentials,
}
