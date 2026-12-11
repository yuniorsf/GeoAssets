using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>DI registration of the field-work photo client (XD01-652).</summary>
public static class FieldWorkPhotoServiceExtensions
{
    /// <summary>
    /// Registers <see cref="RestFieldWorkPhotoClient"/> pointed at <paramref name="baseUrl"/> (the orders root, e.g.
    /// <c>http://localhost:5090/api/field-service/orders</c>) over the <c>"GeoAssetsServer"</c>-named client, as
    /// <see cref="FieldWorkTransitionServiceExtensions.AddFieldWorkTransitionClient"/> does.
    /// </summary>
    public static IServiceCollection AddFieldWorkPhotoClient(this IServiceCollection services, string baseUrl)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseUrl);
        services.AddHttpClient();

        services.AddScoped<IFieldWorkPhotoClient>(sp =>
        {
            var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("GeoAssetsServer");
            client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
            return new RestFieldWorkPhotoClient(client);
        });

        return services;
    }
}
