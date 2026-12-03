namespace GeoAssets.FieldService.Server;

/// <summary>How one request of a kernel identity sync feed ended (XD01-560).</summary>
internal enum KernelIdentitySyncOutcome
{
    /// <summary>The kernel answered 2xx.</summary>
    Synced,

    /// <summary>The kernel answered 401: no or an invalid <c>GeoAssets.ServiceCaller</c> token.</summary>
    Unauthorized,

    /// <summary>The kernel answered 403: the token is valid but its caller may not read the feed.</summary>
    Forbidden,

    /// <summary>This host's <c>GeoAssets.ServiceCaller</c> token could not be acquired; nothing was sent.</summary>
    TokenUnavailable,

    /// <summary>Anything else: the kernel unreachable or answering another error status.</summary>
    Failed,
}
