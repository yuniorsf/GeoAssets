namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// Where the kernel's identity sync feeds are read (XD01-603): <see cref="BaseUrlKey"/> when it is configured, else
/// <see cref="DefaultIdentityBaseUrl"/> — the kernel's <c>/api/identity</c> under the root the host already calls the kernel
/// at (<c>GeoCoreServer:BaseUrl</c> on NeutralOperator.Server and IpBilling.Server), none for a host that named no root.
/// </summary>
internal sealed record KernelIdentitySyncEndpoint(Uri? DefaultIdentityBaseUrl)
{
    /// <summary>The base URL of the kernel's identity API the sync feeds are read under, e.g. <c>http://kernel:8080/api/identity</c>.</summary>
    public const string BaseUrlKey = "OrganizationGrantSync:CoreApiBaseUrl";

    /// <summary>The configured <see cref="BaseUrlKey"/>, else <see cref="DefaultIdentityBaseUrl"/>; null when neither is set.</summary>
    public string? BaseUrlFrom(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var configured = configuration[BaseUrlKey];
        return string.IsNullOrWhiteSpace(configured) ? DefaultIdentityBaseUrl?.AbsoluteUri : configured;
    }

    /// <summary>The kernel's identity API under <paramref name="kernelBaseAddress"/> (its root); null for none.</summary>
    public static KernelIdentitySyncEndpoint UnderKernelRoot(Uri? kernelBaseAddress) =>
        new(kernelBaseAddress is null ? null : new Uri(kernelBaseAddress.AbsoluteUri.TrimEnd('/') + "/api/identity", UriKind.Absolute));
}
