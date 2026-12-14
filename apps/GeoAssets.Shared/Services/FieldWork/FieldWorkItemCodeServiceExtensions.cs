using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>DI registration of the field-work item code client (XD01-674).</summary>
public static class FieldWorkItemCodeServiceExtensions
{
    /// <summary>
    /// Registers <see cref="RestFieldWorkItemCodeClient"/> pointed at <paramref name="baseUrl"/> (the orders root, e.g.
    /// <c>http://localhost:5090/api/field-service/orders</c>) over the <c>"GeoAssetsServer"</c>-named client, as
    /// <see cref="FieldWorkPhotoServiceExtensions.AddFieldWorkPhotoClient"/> does.
    /// </summary>
    public static IServiceCollection AddFieldWorkItemCodeClient(this IServiceCollection services, string baseUrl)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseUrl);
        services.AddHttpClient();

        services.AddScoped<IFieldWorkItemCodeClient>(sp =>
        {
            var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("GeoAssetsServer");
            client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
            return new RestFieldWorkItemCodeClient(client);
        });

        return services;
    }
}
