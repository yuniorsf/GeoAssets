using GeoAssets.Identity.Authentication;
using GeoAssets.Workflow.Targets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace GeoAssets.Workflow.Rest;

/// <summary>
/// Registration of a vertical host's machine-to-machine clients of the kernel (XD01-382): the global target ledger
/// (<see cref="ITargetLedgerClient"/>), the bootstrap registration (<see cref="IVerticalRegistrationClient"/>) and the
/// generic organization-grant API (<see cref="IOrganizationGrantClient"/>, XD01-385), all against the kernel's root URL and
/// authenticating with the host's registered <see cref="IServiceAuthTokenProvider"/>. Given the gateway's root as well, the
/// ledger and registration clients reach a distributor silo through it (ADR-003 D2, XD01-520). The asset types of an order's
/// source catalog (<see cref="ISourceAssetTypeReader"/>, XD01-566) are read the same way, cached per source
/// (<see cref="SourceAssetTypeCacheOptions"/>).
/// </summary>
public static class KernelClientServiceExtensions
{
    /// <summary>The named <see cref="HttpClient"/> the clients use, with the kernel's root as its base address.</summary>
    public const string HttpClientName = "GeoAssetsKernel:service-caller";

    /// <summary>The named <see cref="HttpClient"/> that reaches the silos, with the gateway's root as its base address.</summary>
    public const string GatewayHttpClientName = "GeoAssetsGateway:service-caller";

    /// <summary>
    /// Registers the clients against <paramref name="kernelBaseUrl"/> and, when given, the silos behind
    /// <paramref name="gatewayBaseUrl"/> (both absolute HTTP(S) URLs). Without a gateway, a call naming a silo throws
    /// <see cref="InvalidOperationException"/>.
    /// </summary>
    /// <exception cref="ArgumentException">A URL is not an absolute HTTP(S) URL.</exception>
    public static IServiceCollection AddKernelServiceCallerClients(
        this IServiceCollection services, string kernelBaseUrl, string? gatewayBaseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(kernelBaseUrl);
        var baseAddress = BaseAddressOf(kernelBaseUrl, nameof(kernelBaseUrl));
        var gatewayAddress = string.IsNullOrWhiteSpace(gatewayBaseUrl) ? null : BaseAddressOf(gatewayBaseUrl, nameof(gatewayBaseUrl));

        services.AddHttpClient(HttpClientName, client => client.BaseAddress = baseAddress);
        if (gatewayAddress is not null)
            services.AddHttpClient(GatewayHttpClientName, client => client.BaseAddress = gatewayAddress);

        HttpClient? Gateway(IServiceProvider sp) =>
            gatewayAddress is null ? null : sp.GetRequiredService<IHttpClientFactory>().CreateClient(GatewayHttpClientName);

        services.AddTransient<ITargetLedgerClient>(sp => new RestTargetLedgerClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName),
            sp.GetService<IServiceAuthTokenProvider>(),
            Gateway(sp)));
        services.AddTransient<IVerticalRegistrationClient>(sp => new RestVerticalRegistrationClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName),
            sp.GetService<IServiceAuthTokenProvider>(),
            Gateway(sp)));
        services.AddTransient<IOrganizationGrantClient>(sp => new RestOrganizationGrantClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName),
            sp.GetService<IServiceAuthTokenProvider>()));

        // The asset types of an order's source (XD01-566): the kernel's or a silo's, read as the service caller, cached per source.
        services.AddOptions<SourceAssetTypeCacheOptions>();
        services.TryAddSingleton(sp => new SourceAssetTypeCache(
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetRequiredService<IOptions<SourceAssetTypeCacheOptions>>().Value));
        services.AddTransient<ISourceAssetTypeReader>(sp => new CachingSourceAssetTypeReader(
            new RestSourceAssetTypeReader(
                sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName),
                sp.GetService<IServiceAuthTokenProvider>(),
                Gateway(sp)),
            sp.GetRequiredService<SourceAssetTypeCache>()));

        return services;
    }

    private static Uri BaseAddressOf(string url, string parameterName)
    {
        if (!Uri.TryCreate(url.TrimEnd('/') + "/", UriKind.Absolute, out var address)
            || (!string.Equals(address.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException($"'{url}' is not an absolute HTTP(S) URL.", parameterName);
        }

        return address;
    }
}
