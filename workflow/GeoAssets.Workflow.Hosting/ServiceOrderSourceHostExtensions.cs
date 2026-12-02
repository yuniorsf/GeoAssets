using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// Lets a host take service orders on distributor-silo features (ADR-003 D1, XD01-519): <c>POST service-orders</c> then
/// accepts an order whose <c>sourceTenantDomain</c> is one of the <see cref="ServiceOrderSourceOptions"/> silos, for that
/// silo's owning organization.
/// </summary>
public static class ServiceOrderSourceHostExtensions
{
    public static IServiceCollection AddServiceOrderSiloSources(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<ServiceOrderSourceOptions>()
            .Bind(configuration.GetSection(ServiceOrderSourceOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<ServiceOrderSourceOptions>, ServiceOrderSourceOptionsValidator>());

        return services;
    }
}
