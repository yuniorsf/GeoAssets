namespace GeoAssets.FieldService.Server;

/// <summary>
/// The kernel's root address (XD01-579) — where <c>AddKernelIdentity</c> asks who the caller is
/// (<c>{root}/api/identity/me</c>) — derived from this host's <c>GeoCoreServer:BaseUrl</c>, which names the kernel's
/// <c>/api/geoassets</c> routes (asset reads, mutation batches): the same address without those two segments, so a
/// kernel behind a path prefix keeps it.
/// </summary>
internal static class KernelRootAddress
{
    private const string GeoCoreRoutes = "/api/geoassets";

    /// <summary>The kernel's root for <paramref name="geoCoreBaseUrl"/>; throws when it is not an HTTP(S) <c>…/api/geoassets</c> address.</summary>
    public static Uri FromGeoCoreBaseUrl(string geoCoreBaseUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(geoCoreBaseUrl);

        if (!Uri.TryCreate(geoCoreBaseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var address)
            || (!string.Equals(address.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            || !address.AbsolutePath.TrimEnd('/').EndsWith(GeoCoreRoutes, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Configuration 'GeoCoreServer:BaseUrl' ('{geoCoreBaseUrl}') must be the kernel's absolute HTTP(S) " +
                "'/api/geoassets' address, e.g. http://geoassets-server:8080/api/geoassets.");
        }

        return new Uri(address, "../../");
    }
}
