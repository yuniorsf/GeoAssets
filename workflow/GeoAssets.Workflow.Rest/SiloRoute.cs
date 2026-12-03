using GeoAssets.Core.Providers;

namespace GeoAssets.Workflow.Rest;

/// <summary>
/// Where a vertical host's machine-to-machine call goes (ADR-003 D2, XD01-520): the kernel's root for the kernel (no tenant
/// domain), else the gateway, with the silo's <see cref="TenantDomain.Header"/> — the gateway's silo routes take it there.
/// </summary>
internal static class SiloRoute
{
    /// <summary>The client for <paramref name="tenantDomain"/>: <paramref name="kernel"/> for null, else <paramref name="gateway"/>.</summary>
    /// <exception cref="ArgumentException"><paramref name="tenantDomain"/> is not a host name.</exception>
    /// <exception cref="InvalidOperationException">A silo is named and the host configured no gateway.</exception>
    public static HttpClient ClientFor(HttpClient kernel, HttpClient? gateway, string? tenantDomain)
    {
        if (tenantDomain is null) return kernel;
        if (!TenantDomain.IsValid(tenantDomain))
            throw new ArgumentException($"'{tenantDomain}' is not a tenant domain (a host name).", nameof(tenantDomain));

        return gateway ?? throw new InvalidOperationException(
            $"No gateway is configured to reach the silo '{tenantDomain}': set GeoCoreServer:GatewayBaseUrl.");
    }

    /// <summary>Adds <see cref="TenantDomain.Header"/> to <paramref name="request"/> for a silo; nothing for the kernel.</summary>
    public static void Address(HttpRequestMessage request, string? tenantDomain)
    {
        if (tenantDomain is not null) request.Headers.Add(TenantDomain.Header, tenantDomain);
    }

    /// <summary>"the kernel's target ledger" or "the target ledger of 'coelba.local'", for messages.</summary>
    public static string LedgerOf(string? tenantDomain) =>
        tenantDomain is null ? "The kernel's target ledger" : $"The target ledger of '{tenantDomain}'";
}
