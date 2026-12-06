using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization;
using GeoAssets.Workflow.Persistence.Outbox;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// The kernel identity sync of a vertical host (XD01-290/XD01-328, the chassis' since XD01-603): the organization-grant and
/// scoped-role mirrors of the host's <c>ServiceOrderDbContext</c>, which its row-level security and cross-organization reads
/// decide by. The clients — <see cref="HttpOrganizationGrantSyncClient"/> and <see cref="HttpScopedRoleAssignmentSyncClient"/>
/// on the named client <see cref="HttpOrganizationGrantSyncClient.HttpClientName"/> — call the kernel as the
/// <c>GeoAssets.ServiceCaller</c> service principal (XD01-560): their pipeline is <see cref="KernelIdentitySyncOutcomeHandler"/>
/// around <see cref="ServiceCallerBearerTokenHandler"/> (the host's <see cref="IServiceAuthTokenProvider"/>, as for every other
/// kernel client). The <see cref="KernelIdentitySyncHealthCheck"/> is tagged
/// <see cref="VerticalRegistrationHealthCheck.ReadinessTag"/>, so the chassis' <c>/readyz</c>
/// (<see cref="VerticalRegistrationHostExtensions.MapVerticalReadiness"/>) reports it; a host without the bootstrap registration
/// maps its own with <see cref="MapKernelIdentitySyncReadiness"/>.
/// </summary>
public static class KernelIdentitySyncServiceExtensions
{
    /// <summary>The readiness probe <see cref="MapKernelIdentitySyncReadiness"/> maps (the chassis' route).</summary>
    public const string ReadinessRoute = "/readyz";

    /// <summary>
    /// The whole sync: the clients (<see cref="AddKernelIdentitySyncClients"/>), the chassis' <c>OrganizationGrantSyncWorker</c>
    /// and <c>ScopedRoleAssignmentSyncWorker</c> with the reader of both mirrors, and <see cref="OrganizationGrantSyncOptions"/>
    /// bound from <c>OrganizationGrantSync</c>. The feeds are read under <c>OrganizationGrantSync:CoreApiBaseUrl</c>, else —
    /// given <paramref name="kernelBaseAddress"/>, the kernel's root — under its <c>/api/identity</c>.
    /// </summary>
    public static IServiceCollection AddKernelIdentitySync(
        this IServiceCollection services, IConfiguration configuration, Uri? kernelBaseAddress = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddKernelIdentitySyncClients(kernelBaseAddress);
        services.AddOrganizationGrantSync();
        services.Configure<OrganizationGrantSyncOptions>(configuration.GetSection(OrganizationGrantSyncOptions.SectionName));
        services.AddScopedRoleAssignmentSync();
        return services;
    }

    /// <summary>
    /// The two feed clients and the <see cref="KernelIdentitySyncHealthCheck"/>; the workers are the host's to add
    /// (<see cref="AddKernelIdentitySync"/> adds them). <paramref name="kernelBaseAddress"/> as in <see cref="AddKernelIdentitySync"/>.
    /// </summary>
    public static IServiceCollection AddKernelIdentitySyncClients(this IServiceCollection services, Uri? kernelBaseAddress = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(KernelIdentitySyncEndpoint.UnderKernelRoot(kernelBaseAddress));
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
    /// Healthy, 503 otherwise. Not for a host that maps <see cref="VerticalRegistrationHostExtensions.MapVerticalReadiness"/>,
    /// the same route over the same tag.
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
