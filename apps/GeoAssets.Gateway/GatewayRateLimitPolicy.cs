namespace GeoAssets.Gateway;

/// <summary>
/// The gateway's rate-limit policies (XD01-393), each its own partitioned token bucket with its own
/// <c>RateLimiting:&lt;policy&gt;</c> settings, so exhausting one never rejects a request of the other.
/// </summary>
internal enum GatewayRateLimitPolicy
{
    /// <summary>Every proxied API call — <c>RateLimiting:Api</c>.</summary>
    Api,

    /// <summary>The map traffic a pan issues by the dozen — the OGC <see cref="GatewayRouteCatalog.WmsPath"/>, <see cref="GatewayRouteCatalog.WfsPath"/> and the <see cref="GatewayRouteCatalog.TilesPathPrefix"/> tiles (XD01-434) — <c>RateLimiting:Tiles</c>.</summary>
    Tiles,

    /// <summary>
    /// Every request of a trusted internal service (XD01-584) — a token that <em>validated</em> and holds the
    /// <c>GeoAssets.ServiceCaller</c> app role, on any path — <c>RateLimiting:Service</c>, one bucket per calling app, so a
    /// service's traffic on behalf of every user never spends nor waits on the users' <see cref="Api"/>/<see cref="Tiles"/> buckets.
    /// </summary>
    Service,
}
