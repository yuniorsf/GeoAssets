using System.Text.RegularExpressions;

namespace GeoAssets.Core.Providers;

/// <summary>
/// The distributor silo a provider entry reaches through the gateway (XD01-473 WMS, XD01-477 WFS, XD01-484 REST): a DNS
/// host name such as <c>coelba.local</c>, sent as the <see cref="Header"/> of the entry's requests — and, for the REST
/// entry's tiles, the <c>/silos/{tenantDomain}/tiles/**</c> path segment of the gateway (XD01-483).
/// </summary>
public static partial class TenantDomain
{
    /// <summary>The header that routes a request on the gateway to a distributor silo.</summary>
    public const string Header = "X-Tenant-Domain";

    /// <summary>Whether <paramref name="value"/> is a host name (labels of letters, digits and inner hyphens, dot-separated,
    /// at most 253 characters) — it travels as a request header and a URL path segment.</summary>
    public static bool IsValid(string? value) => value is not null && Pattern().IsMatch(value);

    [GeneratedRegex(@"^(?=.{1,253}$)[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Pattern();
}
