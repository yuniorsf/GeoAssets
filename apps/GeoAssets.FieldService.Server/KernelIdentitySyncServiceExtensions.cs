using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// The kernel identity sync clients (XD01-290/XD01-328) as the <c>GeoAssets.ServiceCaller</c> service principal (XD01-560):
/// <see cref="HttpOrganizationGrantSyncClient"/> and <see cref="HttpScopedRoleAssignmentSyncClient"/> on the named client
/// <see cref="HttpOrganizationGrantSyncClient.HttpClientName"/>, whose pipeline is <see cref="KernelIdentitySyncOutcomeHandler"/>
/// around <see cref="ServiceCallerBearerTokenHandler"/> (the host's <see cref="IServiceAuthTokenProvider"/>, as for every other
/// kernel client), plus the <see cref="KernelIdentitySyncHealthCheck"/> and the <c>/readyz</c> route that reports it.
/// </summary>
internal static class KernelIdentitySyncServiceExtensions
{
    /// <summary>The readiness probe <see cref="MapKernelIdentitySyncReadiness"/> maps (the chassis' route).</summary>
    public const string ReadinessRoute = "/readyz";

    public static IServiceCollection AddKernelIdentitySyncClients(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<KernelIdentitySyncState>();
        services.TryAddSingleton<KernelIdentitySyncMetrics>();
        services.TryAddTransient<KernelIdentitySyncOutcomeHandler>();
        services.TryAddTransient(sp => new ServiceCallerBearerTokenHandler(sp.GetService<IServiceAuthTokenProvider>()));
        services.AddHttpClient(HttpOrganizationGrantSyncClient.HttpClientName)
            .AddHttpMessageHandler<KernelIdentitySyncOutcomeHandler>()
            .AddHttpMessageHandler<ServiceCallerBearerTokenHandler>();

        services.AddSingleton<IOrganizationGrantSyncClient, HttpOrganizationGrantSyncClient>();
        services.AddSingleton<IScopedRoleAssignmentSyncClient, HttpScopedRoleAssignmentSyncClient>();

        services.AddHealthChecks()
            .AddCheck<KernelIdentitySyncHealthCheck>(KernelIdentitySyncHealthCheck.Name, tags: [KernelIdentitySyncHealthCheck.ReadinessTag]);
        return services;
    }

    /// <summary>
    /// <c>GET /readyz</c>, anonymous: 200 when every check tagged <see cref="KernelIdentitySyncHealthCheck.ReadinessTag"/> is
    /// Healthy, 503 otherwise.
    /// </summary>
    public static IEndpointConventionBuilder MapKernelIdentitySyncReadiness(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        return endpoints.MapHealthChecks(ReadinessRoute, new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(KernelIdentitySyncHealthCheck.ReadinessTag),
            ResultStatusCodes =
            {
                [HealthStatus.Healthy] = StatusCodes.Status200OK,
                [HealthStatus.Degraded] = StatusCodes.Status503ServiceUnavailable,
                [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable,
            },
        }).AllowAnonymous();
    }
}
