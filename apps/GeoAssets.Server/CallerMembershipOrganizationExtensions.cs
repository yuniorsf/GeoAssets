using GeoAssets.Core.Services;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GeoAssets.Server;

/// <summary>
/// The caller's organization for the request (XD01-471, XD01-492). Entra CIAM tokens carry no organization claim, so
/// without the membership every caller resolves to no organization and reads only the shared features: on a distributor
/// silo, whose features all belong to the company's organization, WMS and the map draw nothing.
/// </summary>
/// <remarks>
/// <para>The organization itself is <see cref="ICallerOrganizationResolver"/>'s (XD01-492) — the token's claim, else the
/// active membership, none when they disagree — the one the authorization context, its
/// <see cref="GeoClaimTypes.OrganizationId"/> claim and the organization resource checks use. This middleware applies it to
/// the request: a caller whose token and identity record name different organizations is refused (<c>403</c>,
/// <see cref="MismatchProblemCode"/>) before anything reads or writes; and, when <see cref="EnabledKey"/> is on, a caller
/// whose organization comes from the membership has it recorded (<see cref="CallerMembershipOrganization"/>) as its data
/// scope, read by <see cref="HttpTenantContext"/>.</para>
/// <para><see cref="EnabledKey"/> gates the data scope only, and is off by default: an organization's provider refuses
/// writes to shared rows, so turning it on where users who have an organization edit shared features stops those edits
/// and makes their new features organization-owned. The distributor silos turn it on.</para>
/// </remarks>
public static partial class CallerMembershipOrganizationExtensions
{
    /// <summary>The setting that makes the membership organization the data scope (a boolean, default <c>false</c>).</summary>
    public const string EnabledKey = "GeoAssets:Tenancy:OrganizationFromMembership";

    /// <summary>The problem code of a request refused for a token/membership organization mismatch.</summary>
    public const string MismatchProblemCode = "organization.mismatch";

    /// <summary>Registers the request's <see cref="CallerMembershipOrganization"/>, empty until the middleware sets it.</summary>
    public static IServiceCollection AddCallerMembershipOrganization(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<CallerMembershipOrganization>();
        return services;
    }

    /// <summary>
    /// Refuses a caller whose token and identity record name different organizations, and — when <see cref="EnabledKey"/>
    /// is on — records the membership organization of an authenticated caller whose token carries none, for an active user
    /// who has one. A <c>GeoAssets.ServiceCaller</c> service principal, an inactive user and a user without an organization
    /// stay organization-less. A caller with neither a token organization nor the setting on costs nothing here. Call after
    /// authentication and authorization, before anything reads the caller's catalog.
    /// </summary>
    public static IApplicationBuilder UseCallerMembershipOrganization(this IApplicationBuilder app, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(configuration);

        var membershipScope = configuration.GetValue<bool>(EnabledKey);
        return app.Use((context, next) => ResolveAsync(context, next, membershipScope));
    }

    private static async Task ResolveAsync(HttpContext context, RequestDelegate next, bool membershipScope)
    {
        // A GeoAssets.ServiceCaller service principal has no membership: its organization is the one kernel code enters for
        // the unit of work, and its policies never consult the identity database, so neither does this (no JIT record).
        if (context.User.Identity?.IsAuthenticated == true && !context.User.IsInRole(GeoAuthorizationHandler.ServiceCallerAppRole))
        {
            var services = context.RequestServices;
            var caller = services.GetService<ICurrentUserAccessor>() is { } accessor
                ? await accessor.GetCurrentUserAsync(context.RequestAborted).ConfigureAwait(false)
                : null;

            if (caller is { ExternalObjectId.Length: > 0 }
                && (caller.OrganizationId != Guid.Empty || membershipScope)
                && services.GetService<ICallerOrganizationResolver>() is { } resolver)
            {
                var organization = await resolver.ResolveAsync(context.RequestAborted).ConfigureAwait(false);
                if (organization.Source == CallerOrganizationSource.Mismatch)
                {
                    LogMismatch(
                        services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CallerMembershipOrganizationExtensions)),
                        context.Request.Path, caller.ExternalObjectId, caller.OrganizationId);
                    await Results.Problem(
                            statusCode: StatusCodes.Status403Forbidden,
                            title: "The caller's organization is ambiguous",
                            detail: "The token names an organization other than the one the user is a member of.",
                            extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = MismatchProblemCode })
                        .ExecuteAsync(context).ConfigureAwait(false);
                    return;
                }

                if (membershipScope && organization is { Source: CallerOrganizationSource.Membership, OrganizationId: { } organizationId })
                    services.GetRequiredService<CallerMembershipOrganization>().Set(organizationId);
            }
        }

        await next(context).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Path}: refused — the token of {ExternalObjectId} names organization {TokenOrganizationId}, not the one its identity record names")]
    private static partial void LogMismatch(ILogger logger, string path, string externalObjectId, Guid tokenOrganizationId);
}
