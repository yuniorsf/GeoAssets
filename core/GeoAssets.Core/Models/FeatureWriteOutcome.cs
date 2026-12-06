namespace GeoAssets.Core.Models;

/// <summary>How a confirmed feature write ended (XD01-494, <see cref="FeatureWriteResult"/>).</summary>
public enum FeatureWriteOutcome
{
    /// <summary>The server accepted it (2xx).</summary>
    Succeeded,

    /// <summary>Not sent: the entry may not write it (a silo's <c>write-access</c> doesn't cover it).</summary>
    NotAllowed,

    /// <summary>The server refused it (403).</summary>
    Forbidden,

    /// <summary>The server doesn't have the feature (404).</summary>
    NotFound,

    /// <summary>The server rejected the request (another 4xx).</summary>
    Rejected,

    /// <summary>The server failed (5xx) or could not be reached.</summary>
    Failed,

    /// <summary>
    /// Not sent: it failed on its way out, before reaching the server, for a reason other than the network (XD01-586) — no
    /// access token could be acquired (the user's session ended), or a request handler failed. Unlike
    /// <see cref="NotAllowed"/> it was applied locally, then rolled back and reported.
    /// </summary>
    NotSent,
}
