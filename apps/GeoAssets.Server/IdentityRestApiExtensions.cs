using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.Identity.Authorization.Modules;
using System.Security.Claims;
using System.Text.Json;
using GeoAssets.Core.Interfaces;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Identity.Authorization.Services;

namespace GeoAssets.Server;

/// <summary>
/// Maps identity/authorization REST endpoints onto any <see cref="IEndpointRouteBuilder"/>
/// (XD01-18) — lets <c>GeoAssets.Web</c> resolve "what can the current user do" against the real
/// server-side identity backend (<c>AddGeoIdentity()</c>, XD01-14) instead of client-only WASM state.
///
/// <c>/me</c> and <c>/policies</c> require only an authenticated caller, via the global
/// <c>AuthorizationOptions.FallbackPolicy</c> (XD01-12). The Users/Roles/Permissions/
/// Organizations/Groups admin endpoints (XD01-54 Phase 1, XD01-128) additionally call
/// <c>.RequireAuthorization("resource:action")</c> — a raw <c>AppPermission.Code</c>, resolved by
/// <see cref="GeoAuthorizationHandler"/> (XD01-15). Permissions are code-seeded and read-only;
/// Organizations/Groups are real admin-managed data with full CRUD, same shape as Users/Roles.
///
/// Production role <em>membership</em> is still sourced from the external provider's roles claim,
/// not the local <c>UserRole</c> table (XD01-19) — the <c>rolesync/*</c> endpoints (XD01-59 Phase
/// 2, XD01-63) don't change that; they let an admin push a locally-defined role and its
/// assignments <em>to</em> the external provider (via <see cref="IRoleAssignmentProvider"/>,
/// server-side only) so that claim ends up populated in the first place.
/// </summary>
public static partial class IdentityRestApiExtensions
{
    private static readonly JsonSerializerOptions _opts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static IEndpointRouteBuilder MapIdentityApi(
        this IEndpointRouteBuilder routes,
        string prefix = "/api/identity")
    {
        MapMeAndPolicies(routes, prefix);
        MapUsersApi(routes, prefix);
        MapRolesApi(routes, prefix);
        MapPermissionsApi(routes, prefix);
        MapOrganizationsApi(routes, prefix);
        MapGroupsApi(routes, prefix);
        MapRoleSyncApi(routes, prefix);
        MapInvitationsApi(routes, prefix);
        MapUserClaimsApi(routes, prefix);
        MapOrganizationGrantSyncApi(routes, prefix);
        ScopedRoleAssignmentSyncRestApiExtensions.MapScopedRoleAssignmentSyncApi(routes, prefix);
        MapModulePermissionsApi(routes, prefix);

        return routes;
    }

    // ── Me / Policies ────────────────────────────────────────────────────────

    private static void MapMeAndPolicies(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapGet($"{prefix}/me", async (IGeoAuthorizationService authService) =>
        {
            var ctx = await authService.GetAuthorizationContextAsync().ConfigureAwait(false);
            var dto = new AuthorizationContextDto(
                Id:             ctx.User.Id,
                Email:          ctx.User.Email,
                DisplayName:    ctx.User.DisplayName,
                OrganizationId: ctx.User.OrganizationId,
                Roles:          ctx.Roles,
                Claims:         ctx.Claims.Select(c => new ClaimDto(c.Type, c.Value)).ToList(),
                Permissions:    ctx.Permissions);

            return Results.Json(dto, _opts);
        });

        routes.MapGet($"{prefix}/policies", async (IPolicyRepository policyRepo) =>
        {
            var policies = await policyRepo.GetAllAsync().ConfigureAwait(false);
            var dtos = policies.Select(p => new PolicyDto(
                Id:           p.Id,
                Name:         p.Name,
                Description:  p.Description,
                Operator:     p.Operator,
                Requirements: p.Requirements
                    .Select(r => new PolicyRequirementDto(r.Type, r.Value, r.ClaimValue))
                    .ToList()));

            return Results.Json(dtos, _opts);
        });
    }

    // ── Users ────────────────────────────────────────────────────────────────

    private static void MapUsersApi(IEndpointRouteBuilder routes, string prefix)
    {

        routes.MapGet($"{prefix}/users", async (IUserRepository userRepo, IServiceProvider services, CancellationToken ct) =>
        {
            var users = await userRepo.GetAllAsync(ct).ConfigureAwait(false);
            return Results.Json(await SummariesAsync(users, services, ct).ConfigureAwait(false), _opts);
        }).RequireAuthorization("users:read");

        routes.MapGet($"{prefix}/users/{{id}}", async (Guid id, IUserRepository userRepo, IServiceProvider services, CancellationToken ct) =>
        {
            var user = await userRepo.GetByIdAsync(id, ct).ConfigureAwait(false);
            if (user is null) return Results.NotFound();

            var roles = await userRepo.GetRolesAsync(id, ct).ConfigureAwait(false);
            return Results.Json(await DetailAsync(user, roles, services, ct).ConfigureAwait(false), _opts);
        }).RequireAuthorization("users:read");

        routes.MapGet($"{prefix}/users/by-external-id/{{oid}}", async (
            string oid, IUserRepository userRepo, IServiceProvider services, CancellationToken ct) =>
        {
            var user = await userRepo.GetByExternalObjectIdAsync(oid, ct).ConfigureAwait(false);
            if (user is null) return Results.NotFound();

            var roles = await userRepo.GetRolesAsync(user.Id, ct).ConfigureAwait(false);
            return Results.Json(await DetailAsync(user, roles, services, ct).ConfigureAwait(false), _opts);
        }).RequireAuthorization("users:read");

        routes.MapPut($"{prefix}/users/{{id}}", async (Guid id, UserUpdateDto dto, IUserRepository userRepo) =>
        {
            var user = await userRepo.GetByIdAsync(id).ConfigureAwait(false);
            if (user is null) return Results.NotFound();

            user.DisplayName    = dto.DisplayName;
            user.IsActive       = dto.IsActive;
            user.OrganizationId = dto.OrganizationId;

            await userRepo.UpdateAsync(user).ConfigureAwait(false);
            await userRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        }).RequireAuthorization("users:edit");
    }

    // ── Roles ────────────────────────────────────────────────────────────────

    private static void MapRolesApi(IEndpointRouteBuilder routes, string prefix)
    {
        MapRoleCrud(routes, prefix);
        MapRolePermissions(routes, prefix);
    }

    private static void MapRoleCrud(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapGet($"{prefix}/roles", async (IRoleRepository roleRepo) =>
        {
            var roles = await roleRepo.GetAllAsync().ConfigureAwait(false);
            return Results.Json(roles.Select(ToSummaryDto), _opts);
        }).RequireAuthorization("roles:read");

        routes.MapGet($"{prefix}/roles/{{id}}", async (Guid id, IRoleRepository roleRepo) =>
        {
            var role = await roleRepo.GetByIdAsync(id).ConfigureAwait(false);
            if (role is null) return Results.NotFound();

            var permissions = await roleRepo.GetPermissionsAsync(id).ConfigureAwait(false);
            var dto = new RoleDetailDto(
                Id:            role.Id,
                Name:          role.Name,
                Description:   role.Description,
                IsBuiltIn:     role.IsBuiltIn,
                PermissionIds: permissions.Select(p => p.Id).ToList());

            return Results.Json(dto, _opts);
        }).RequireAuthorization("roles:read");

        routes.MapPost($"{prefix}/roles", async (RoleWriteDto dto, IRoleRepository roleRepo) =>
        {
            var role = new AppRole { Id = Guid.NewGuid(), Name = dto.Name, Description = dto.Description, IsBuiltIn = false };
            await roleRepo.AddAsync(role).ConfigureAwait(false);
            await roleRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.Created(new Uri($"{prefix}/roles/{role.Id}", UriKind.Relative), null);
        }).RequireAuthorization("roles:edit");

        routes.MapPut($"{prefix}/roles/{{id}}", async (Guid id, RoleWriteDto dto, IRoleRepository roleRepo) =>
        {
            var role = await roleRepo.GetByIdAsync(id).ConfigureAwait(false);
            if (role is null) return Results.NotFound();

            role.Name        = dto.Name;
            role.Description = dto.Description;

            await roleRepo.UpdateAsync(role).ConfigureAwait(false);
            await roleRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        }).RequireAuthorization("roles:edit");

        routes.MapDelete($"{prefix}/roles/{{id}}", async (Guid id, IRoleRepository roleRepo) =>
        {
            var role = await roleRepo.GetByIdAsync(id).ConfigureAwait(false);
            if (role is null) return Results.NotFound();
            if (role.IsBuiltIn)
                return Results.Json(new { reason = "Built-in roles cannot be deleted." },
                    statusCode: StatusCodes.Status409Conflict);

            await roleRepo.DeleteAsync(id).ConfigureAwait(false);
            await roleRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        }).RequireAuthorization("roles:delete");
    }

    private static void MapRolePermissions(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapPost($"{prefix}/roles/{{id}}/permissions/{{permId}}", async (Guid id, Guid permId, IRoleRepository roleRepo) =>
        {
            await roleRepo.GrantPermissionAsync(id, permId).ConfigureAwait(false);
            await roleRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        }).RequireAuthorization("roles:edit");

        routes.MapDelete($"{prefix}/roles/{{id}}/permissions/{{permId}}", async (Guid id, Guid permId, IRoleRepository roleRepo) =>
        {
            await roleRepo.RevokePermissionAsync(id, permId).ConfigureAwait(false);
            await roleRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        }).RequireAuthorization("roles:edit");
    }

    // ── Permissions ──────────────────────────────────────────────────────────

    private static void MapPermissionsApi(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapGet($"{prefix}/permissions", async (IPermissionRepository permissionRepo) =>
        {
            var permissions = await permissionRepo.GetAllAsync().ConfigureAwait(false);
            return Results.Json(permissions.Select(ToDto), _opts);
        }).RequireAuthorization("permissions:read");
    }

    // ── Organizations (XD01-128) ────────────────────────────────────────────

    private static void MapOrganizationsApi(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapGet($"{prefix}/organizations", async (IOrganizationRepository orgRepo) =>
        {
            var orgs = await orgRepo.GetAllAsync().ConfigureAwait(false);
            return Results.Json(orgs.Select(ToDto), _opts);
        }).RequireAuthorization("organizations:read");

        routes.MapGet($"{prefix}/organizations/{{id}}", async (Guid id, IOrganizationRepository orgRepo) =>
        {
            var org = await orgRepo.GetByIdAsync(id).ConfigureAwait(false);
            return org is null ? Results.NotFound() : Results.Json(ToDto(org), _opts);
        }).RequireAuthorization("organizations:read");

        routes.MapGet($"{prefix}/organizations/{{id}}/users", async (
            Guid id, IOrganizationRepository orgRepo, IServiceProvider services, CancellationToken ct) =>
        {
            var users = await orgRepo.GetUsersAsync(id, ct).ConfigureAwait(false);
            return Results.Json(await SummariesAsync(users, services, ct).ConfigureAwait(false), _opts);
        }).RequireAuthorization("organizations:read");

        routes.MapPost($"{prefix}/organizations", async (
            OrganizationWriteDto dto, ClaimsPrincipal caller, IOrganizationRepository orgRepo, IProjectRepository projects,
            TimeProvider timeProvider) =>
        {
            if (dto.Id is { } requestedId && await RequestedOrganizationIdProblemAsync(requestedId, caller, orgRepo).ConfigureAwait(false) is { } problem)
                return problem;

            var org = new Organization
            {
                Id          = dto.Id ?? Guid.NewGuid(),
                Name        = dto.Name,
                Slug        = dto.Slug,
                Description = dto.Description,
                IsActive    = dto.IsActive,
                CreatedAt   = timeProvider.GetUtcNow().UtcDateTime,
            };
            await orgRepo.AddAsync(org).ConfigureAwait(false);
            await orgRepo.SaveChangesAsync().ConfigureAwait(false);

            // XD01-144: a brand-new org gets a usable default Project immediately, not just on
            // the next server restart (when SeedDefaultProjectsAsync would otherwise catch it).
            await DefaultProjectSeeder.EnsureDefaultProjectAsync(projects, org.Id, timeProvider).ConfigureAwait(false);

            return Results.Created(new Uri($"{prefix}/organizations/{org.Id}", UriKind.Relative), null);
        }).RequireAuthorization("organizations:edit");

        routes.MapPut($"{prefix}/organizations/{{id}}", async (Guid id, OrganizationWriteDto dto, IOrganizationRepository orgRepo) =>
        {
            var org = await orgRepo.GetByIdAsync(id).ConfigureAwait(false);
            if (org is null) return Results.NotFound();

            org.Name        = dto.Name;
            org.Slug        = dto.Slug;
            org.Description = dto.Description;
            org.IsActive    = dto.IsActive;

            await orgRepo.UpdateAsync(org).ConfigureAwait(false);
            await orgRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        }).RequireAuthorization("organizations:edit");
    }

    /// <summary>Problem code of an organization id a caller may not choose (<see cref="OrganizationWriteDto.Id"/>, XD01-518).</summary>
    public const string OrganizationIdNotAllowedProblemCode = "organization.id-not-allowed";

    /// <summary>Problem code of an empty requested organization id.</summary>
    public const string InvalidOrganizationIdProblemCode = "organization.invalid-id";

    /// <summary>Problem code of a requested organization id that already exists.</summary>
    public const string OrganizationConflictProblemCode = "organization.conflict";

    /// <summary>
    /// Why an organization cannot be created with <paramref name="requestedId"/> (XD01-518, ADR-003 D4), or <c>null</c>: only a
    /// <c>GeoAssets.ServiceCaller</c> chooses the id — provisioning a distributor's silo with its kernel id — never a user, even
    /// an administrator (403); the empty id is refused (400), and so is an id that exists (409; the well-known
    /// <c>GeoAssets Default</c> included).
    /// </summary>
    private static async Task<IResult?> RequestedOrganizationIdProblemAsync(
        Guid requestedId, ClaimsPrincipal caller, IOrganizationRepository orgRepo)
    {
        if (!caller.IsInRole(GeoAuthorizationHandler.ServiceCallerAppRole))
            return OrganizationProblem(StatusCodes.Status403Forbidden, OrganizationIdNotAllowedProblemCode,
                "Only a service caller may choose an organization's id.");

        if (requestedId == Guid.Empty)
            return OrganizationProblem(StatusCodes.Status400BadRequest, InvalidOrganizationIdProblemCode,
                "An organization's id cannot be empty.");

        return await orgRepo.GetByIdAsync(requestedId).ConfigureAwait(false) is null
            ? null
            : OrganizationProblem(StatusCodes.Status409Conflict, OrganizationConflictProblemCode,
                "An organization with this id already exists.");
    }

    private static IResult OrganizationProblem(int status, string code, string title) =>
        Results.Problem(
            statusCode: status,
            title: title,
            extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = code });

    /// <summary>
    /// Pull-based <see cref="OrganizationGrant"/> change feed (XD01-290) for vertical
    /// microservices whose own database is isolated from this host's shared database and can no
    /// longer reference <c>OrganizationGrants</c> directly from a Row-Level-Security policy — see
    /// <c>OrganizationGrantSyncWorker</c>/<c>HttpOrganizationGrantSyncClient</c> in
    /// <c>GeoAssets.Workflow.EFCore</c>/<c>GeoAssets.FieldService.Server</c> for the consumer.
    ///
    /// Authorized the same way <c>mutation-batches</c> is — a real permission code standing in
    /// for genuine service-to-service authentication, which this host doesn't have yet (tracked
    /// separately, XD01-299); not this ticket's gap to close.
    /// </summary>
    private static void MapOrganizationGrantSyncApi(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapGet($"{prefix}/organization-grants/sync", async (
            long after,
            int take,
            IOrganizationGrantRepository grantRepo,
            CancellationToken ct) =>
        {
            var batch = await grantRepo
                .GetSyncBatchAsync(after, Math.Clamp(take <= 0 ? 500 : take, 1, 1000), ct)
                .ConfigureAwait(false);
            return Results.Json(batch, _opts);
        }).RequireAuthorization("organizations:read");
    }

    private static UserSummaryDto ToSummaryDto(AppUser u) =>
        new(u.Id, u.Email, u.DisplayName, u.IsActive, u.OrganizationId);

    /// <summary>The users' summaries with their organizations' names, resolved in one lookup (XD01-682).</summary>
    private static Task<IReadOnlyList<UserSummaryDto>> SummariesAsync(
        IEnumerable<AppUser> users, IServiceProvider services, CancellationToken ct) =>
        IdentityDtoDisplayNames.WithNamesAsync([.. users.Select(ToSummaryDto)], IdentityDtoDisplayNames.DirectoryOf(services), ct);

    /// <summary>The user's detail with its roles' names and its organization's name (XD01-682).</summary>
    private static Task<UserDetailDto> DetailAsync(
        AppUser user, IReadOnlyList<AppRole> roles, IServiceProvider services, CancellationToken ct)
    {
        var dto = new UserDetailDto(
            Id:             user.Id,
            Email:          user.Email,
            DisplayName:    user.DisplayName,
            IsActive:       user.IsActive,
            OrganizationId: user.OrganizationId,
            CreatedAt:      user.CreatedAt,
            LastLoginAt:    user.LastLoginAt,
            RoleIds:        roles.Select(r => r.Id).ToList())
        {
            RoleNames = roles.Select(r => r.Name).ToList(),
        };

        return IdentityDtoDisplayNames.WithNamesAsync(dto, IdentityDtoDisplayNames.DirectoryOf(services), ct);
    }

    /// <summary>The invitations with their inviters' display names, resolved in one lookup (XD01-682).</summary>
    private static Task<IReadOnlyList<PendingInvitationDto>> InvitationsWithNamesAsync(
        IEnumerable<PendingInvitation> invitations, IServiceProvider services, CancellationToken ct) =>
        IdentityDtoDisplayNames.WithNamesAsync([.. invitations.Select(ToDto)], IdentityDtoDisplayNames.DirectoryOf(services), ct);

    private static RoleSummaryDto ToSummaryDto(AppRole r) =>
        new(r.Id, r.Name, r.Description, r.IsBuiltIn);

    private static PermissionDto ToDto(AppPermission p) =>
        new(p.Id, p.Code, p.Resource, p.Action, p.Description);

    private static OrganizationDto ToDto(Organization o) =>
        new(o.Id, o.Name, o.Slug, o.Description, o.IsActive, o.CreatedAt);

    private static GroupDto ToDto(AppGroup g) =>
        new(g.Id, g.Name, g.Description, g.OrganizationId, g.IsActive, g.CreatedAt);

    private static PendingInvitationDto ToDto(PendingInvitation i) =>
        new(i.Id, i.Email, i.ExternalObjectId, i.InvitedByUserId, i.InvitedAt, i.RedeemedAt, i.Status);

    private static UserClaimDto ToDto(UserClaim c) => new(c.Id, c.Type, c.Value);

    /// <summary>
    /// <c>PUT {prefix}/verticals/{verticalId}/permissions</c> (XD01-377): an out-of-process vertical publishes its
    /// permissions and role bundles — the same idempotent upsert the in-process modules' <c>IModulePermissionContributor</c>s
    /// get at startup. Only a trusted service principal (the <c>GeoAssets.ServiceCaller</c> app role) may call it. Answers
    /// 400 for an invalid set, else 200 <c>{ verticalId, changed }</c>; it never deletes a permission or a grant.
    /// </summary>
    private static void MapModulePermissionsApi(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapPut($"{prefix}/verticals/{{verticalId}}/permissions", async (
            string verticalId, ModulePermissionSet? set, GeoIdentityDbContext db, CancellationToken ct) =>
        {
            if (set is null) return Results.BadRequest(new { error = "The permission set is missing." });
            if (set.FindProblem() is { } problem) return Results.BadRequest(new { error = problem });

            var changed = await GeoAssets.Identity.GeoIdentitySeeder.ApplyModulePermissionsAsync(db, set, ct).ConfigureAwait(false);
            return Results.Ok(new { verticalId, changed });
        }).RequireAuthorization(policy => policy.RequireRole(GeoAuthorizationHandler.ServiceCallerAppRole));
    }
}
