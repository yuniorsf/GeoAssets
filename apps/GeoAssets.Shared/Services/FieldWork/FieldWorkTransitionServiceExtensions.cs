using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>DI registration for the guarded field-work transition client (XD01-295).</summary>
public static class FieldWorkTransitionServiceExtensions
{
    /// <summary>
    /// Registers <see cref="RestFieldWorkTransitionClient"/> pointed at <paramref name="baseUrl"/>
    /// (e.g. <c>http://localhost:5090/api/field-service/orders</c>). Uses the already-registered
    /// <c>"GeoAssetsServer"</c>-named <see cref="HttpClient"/> if the host configured one with an
    /// auth handler attached, otherwise falls back to an anonymous client — same convention as
    /// <see cref="GeoAssets.Shared.Services.Offline.OfflineSyncServiceExtensions.AddFieldServiceOfflineSync"/>.
    /// </summary>
    public static IServiceCollection AddFieldWorkTransitionClient(this IServiceCollection services, string baseUrl)
    {
        services.AddHttpClient();

        services.AddScoped<IFieldWorkTransitionClient>(sp =>
        {
            var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("GeoAssetsServer");
            client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
            return new RestFieldWorkTransitionClient(client);
        });

        return services;
    }

    /// <summary>
    /// XD01-653: registers <see cref="RestFtthDropInstallTransitionClient"/> pointed at <paramref name="baseUrl"/> (e.g.
    /// <c>http://localhost:5090/api/field-service/isp/ftth-drop-install</c>), over the same named client.
    /// </summary>
    public static IServiceCollection AddFtthDropInstallTransitionClient(this IServiceCollection services, string baseUrl)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseUrl);
        services.AddHttpClient();

        services.AddScoped<IFtthDropInstallTransitionClient>(sp =>
        {
            var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("GeoAssetsServer");
            client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
            return new RestFtthDropInstallTransitionClient(client);
        });

        return services;
    }

    /// <summary>
    /// XD01-650: registers <see cref="RestFieldWorkDispatchClient"/> pointed at <paramref name="fieldServiceBaseUrl"/> (FieldService's
    /// <c>…/api/field-service</c>, through the gateway on the Web), over the same named client.
    /// </summary>
    public static IServiceCollection AddFieldWorkDispatchClient(this IServiceCollection services, string fieldServiceBaseUrl)
    {
        ArgumentException.ThrowIfNullOrEmpty(fieldServiceBaseUrl);
        services.AddHttpClient();

        services.AddScoped<IFieldWorkDispatchClient>(sp =>
        {
            var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("GeoAssetsServer");
            client.BaseAddress = new Uri(fieldServiceBaseUrl.TrimEnd('/') + "/");
            return new RestFieldWorkDispatchClient(client);
        });

        return services;
    }
}
