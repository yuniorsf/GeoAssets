using GeoAssets.Workflow.Hosting;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// The caller's organization for this host's data scope (XD01-579): the chassis' <c>UseKernelCallerOrganization</c> —
/// the kernel's answer for the caller's own token, read into <see cref="KernelCallerOrganization"/>, which
/// <see cref="KernelTenantContext"/> stamps every FieldService store with — behind the chassis'
/// <c>UseKernelFailureTranslation</c>, so a kernel that refuses the caller (its <c>403 organization.mismatch</c>, answered
/// <c>403</c> with that code — XD01-583), rejects the forwarded token or cannot be reached answers the chassis' problem
/// (<c>502 kernel.token-rejected</c>, <c>503 kernel.unavailable</c>, …) and the request goes no further.
/// <para>
/// Unlike the other vertical hosts, the translation wraps this lookup only, not the routes after it: this host's routes
/// call other HTTP services (the kernel's asset routes, ERP and BSS/OSS systems) and keep their own answers for those
/// failures.
/// </para>
/// </summary>
internal static class KernelCallerOrganizationPipeline
{
    private static readonly object Resolved = new();

    /// <summary>Between <c>UseAuthentication()</c> and <c>UseAuthorization()</c>, as <c>UseGeoAssetsAuthentication()</c> places it (XD01-655).</summary>
    public static IApplicationBuilder UseTranslatedKernelCallerOrganization(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var lookup = app.New();
        lookup.UseKernelFailureTranslation();
        lookup.UseKernelCallerOrganization();
        lookup.Run(context =>
        {
            context.Items[Resolved] = true;
            return Task.CompletedTask;
        });
        var resolve = lookup.Build();

        return app.Use(async (context, next) =>
        {
            await resolve(context).ConfigureAwait(false);
            if (context.Items.Remove(Resolved)) await next(context).ConfigureAwait(false);
        });
    }
}
