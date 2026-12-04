namespace GeoAssets.Provider.PMTiles.Remote;

/// <summary>Why a remote archive's byte range could not be read (XD01-549, <see cref="PMTilesRemoteException.Reason"/>).</summary>
public enum PMTilesRemoteFailure
{
    /// <summary>The server ignored the <c>Range</c> request and answered <c>200</c> (the whole archive): refused, never read.</summary>
    RangeIgnored,

    /// <summary>The server answered <c>416 Range Not Satisfiable</c>.</summary>
    RangeNotSatisfiable,

    /// <summary>The <c>206</c>'s <c>Content-Range</c> is missing, unreadable or not the requested range, or its body is encoded or longer than the range.</summary>
    InvalidContentRange,

    /// <summary>The <c>206</c>'s body ends before the range it announces does.</summary>
    Truncated,

    /// <summary>The archive was replaced since it was opened: its <c>ETag</c>, <c>Last-Modified</c> or length changed.</summary>
    ArchiveChanged,

    /// <summary>The server didn't answer within the request timeout.</summary>
    Timeout,

    /// <summary>The server answered another status (<see cref="PMTilesRemoteException.StatusCode"/>).</summary>
    HttpStatus,

    /// <summary>The request failed before any answer (DNS, connection refused or reset, TLS).</summary>
    Unreachable,
}
