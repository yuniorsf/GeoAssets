using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Authorization.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// Composes a vertical host's tenant resolution over the kernel's answer for the caller (XD01-561):
/// <see cref="AddKernelTenantContext"/> registers <see cref="KernelTenantContext"/> as the host's <see cref="ITenantContext"/>,
/// and <see cref="UseKernelCallerOrganization"/> resolves each authenticated request's <see cref="KernelCallerOrganization"/>
/// through <see cref="IGeoAuthorizationService"/> (<c>AddKernelIdentity</c>'s <see cref="KernelGeoAuthorizationService"/>,
/// which asks the kernel at most once per request — the same answer the chassis' authorization reuses).
/// </summary>
public static class KernelTenantContextExtensions
{
    /// <summary>
    /// Registers the scoped <see cref="KernelCallerOrganization"/>, Core's <see cref="TenantOrganizationScope"/> (unless one
    /// is registered) and <see cref="KernelTenantContext"/> as the only <see cref="ITenantContext"/>, replacing any earlier one.
    /// </summary>
    public static IServiceCollection AddKernelTenantContext(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddScoped<KernelCallerOrganization>();
        services.TryAddScoped<ITenantOrganizationScope, TenantOrganizationScope>();
        services.RemoveAll<ITenantContext>();
        services.AddScoped<ITenantContext, KernelTenantContext>();

        return services;
    }

    /// <summary>
    /// Resolves the authenticated caller's <see cref="KernelCallerOrganization"/> from the kernel before the rest of the
    /// pipeline runs; an anonymous request — and a service principal calling as itself
    /// (<see cref="GeoAuthorizationHandler.ServiceCallerAppRole"/>: no user, so no kernel identity; the organization is the one
    /// its route names, entered in <see cref="ITenantOrganizationScope"/>) — passes through unresolved
    /// (<see cref="Guid.Empty"/>). A kernel failure propagates to <see cref="KernelFailureTranslation.UseKernelFailureTranslation"/>.
    /// Place after <c>UseGeoAssetsAuthentication()</c>.
    /// </summary>
    public static IApplicationBuilder UseKernelCallerOrganization(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.Use(async (context, next) =>
        {
            if (context.User.Identity?.IsAuthenticated == true && !context.User.IsInRole(GeoAuthorizationHandler.ServiceCallerAppRole))
            {
                var authorization = context.RequestServices.GetRequiredService<IGeoAuthorizationService>();
                var authorizationContext = await authorization.GetAuthorizationContextAsync(context.RequestAborted).ConfigureAwait(false);
                context.RequestServices.GetRequiredService<KernelCallerOrganization>().Resolve(authorizationContext.User.OrganizationId);
            }

            await next(context).ConfigureAwait(false);
        });
    }
}
