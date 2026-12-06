namespace GeoAssets.Gateway;

/// <summary>
/// The caller a request's rate-limit bucket belongs to (XD01-398): its partition <paramref name="Key"/>
/// (<c>org:…</c>, <c>sub:…</c>, <c>app:…</c>, <c>ip:…</c> or <see cref="RateLimitPartitionKeyResolver.UnresolvedPartitionKey"/>),
/// the <paramref name="Source"/> that chose it (<c>org</c>|<c>sub</c>|<c>app</c>|<c>ip</c>|<c>unresolved</c>) and the token's
/// <paramref name="Validation"/> outcome. Only the source and the outcome are ever metric tags, never the key.
/// </summary>
internal sealed record PartitionCaller(string Key, string Source, GatewayTokenValidationOutcome Validation)
{
    /// <summary>The <see cref="Source"/> of a trusted internal service (XD01-584): a validated token holding the <c>GeoAssets.ServiceCaller</c> app role.</summary>
    public const string ServiceSource = "app";

    /// <summary>Whether the request is limited by <see cref="GatewayRateLimitPolicy.Service"/> (XD01-584) rather than by its path's policy.</summary>
    public bool IsServiceCaller => string.Equals(Source, ServiceSource, StringComparison.Ordinal);
}
