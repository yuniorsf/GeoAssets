using System.Text.Json;
using GeoAssets.Identity.Directory;
using Microsoft.AspNetCore.Authorization;

namespace GeoAssets.Server;

/// <summary>
/// <c>POST {prefix}/display-names</c> (XD01-682): the kernel's identity directory for the vertical hosts, which hold no
/// identity database of their own — the body is an <see cref="IdentityDisplayNameRequest"/>
/// (<c>{ "userIds": [...], "organizationIds": [...] }</c>), the answer its <see cref="IdentityDisplayNames"/>
/// (<c>{ "users": { id: name }, "organizations": { id: name } }</c>), an id that names nothing simply absent. Resolved by
/// the host's <see cref="IIdentityDisplayNameDirectory"/> (<see cref="RepositoryIdentityDisplayNameDirectory"/>) in one
/// read per collection. A collection of more than <see cref="IdentityDisplayNameRequest.MaxIds"/> ids answers 400
/// <c>application/problem+json</c> with code <see cref="TooManyProblemCode"/>. Only a trusted service principal (the
/// <see cref="GeoAuthorizationHandler.ServiceCallerAppRole"/> app role) may call it, as for the organization-grant API.
/// </summary>
public static class IdentityDisplayNamesRestApiExtensions
{
    /// <summary>The problem code of the 400 a request naming too many ids answers.</summary>
    public const string TooManyProblemCode = "display-names.too-many";

    private static readonly JsonSerializerOptions _opts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static IEndpointRouteBuilder MapIdentityDisplayNamesApi(this IEndpointRouteBuilder routes, string prefix = "/api/identity")
    {
        ArgumentNullException.ThrowIfNull(routes);

        routes.MapPost($"{prefix}/display-names", async (
            IdentityDisplayNameRequest? request, IServiceProvider services, CancellationToken ct) =>
        {
            var userIds = request?.UserIds ?? [];
            var organizationIds = request?.OrganizationIds ?? [];
            if (userIds.Count > IdentityDisplayNameRequest.MaxIds || organizationIds.Count > IdentityDisplayNameRequest.MaxIds)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Too many identities.",
                    detail: $"userIds and organizationIds may each name at most {IdentityDisplayNameRequest.MaxIds} ids.",
                    extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = TooManyProblemCode });
            }

            var names = await IdentityDtoDisplayNames.DirectoryOf(services)
                .ResolveAsync(new IdentityDisplayNameRequest(userIds, organizationIds), ct)
                .ConfigureAwait(false);
            return Results.Json(names, _opts);
        }).RequireAuthorization(ServiceCallerOnly);

        return routes;
    }

    private static void ServiceCallerOnly(AuthorizationPolicyBuilder policy) =>
        policy.RequireRole(GeoAuthorizationHandler.ServiceCallerAppRole);
}
