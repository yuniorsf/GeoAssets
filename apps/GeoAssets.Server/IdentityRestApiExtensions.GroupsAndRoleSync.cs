using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Identity.Authorization.Services;

namespace GeoAssets.Server;

/// <summary>XD01-678: the Groups and Role sync routes of <see cref="IdentityRestApiExtensions.MapIdentityApi"/>.</summary>
public static partial class IdentityRestApiExtensions
{
    // ── Groups (XD01-128) ────────────────────────────────────────────────────

    private static void MapGroupsApi(IEndpointRouteBuilder routes, string prefix)
    {
        MapGroupCrud(routes, prefix);
        MapGroupMembers(routes, prefix);
    }

    private static void MapGroupCrud(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapGet($"{prefix}/groups", async (IGroupRepository groupRepo) =>
        {
            var groups = await groupRepo.GetAllAsync().ConfigureAwait(false);
            return Results.Json(groups.Select(ToDto), _opts);
        }).RequireAuthorization("groups:read");

        routes.MapGet($"{prefix}/groups/{{id}}", async (Guid id, IGroupRepository groupRepo) =>
        {
            var group = await groupRepo.GetByIdAsync(id).ConfigureAwait(false);
            return group is null ? Results.NotFound() : Results.Json(ToDto(group), _opts);
        }).RequireAuthorization("groups:read");

        routes.MapPost($"{prefix}/groups", async (
            GroupWriteDto dto, IGroupRepository groupRepo, TimeProvider timeProvider) =>
        {
            var group = new AppGroup
            {
                Id             = Guid.NewGuid(),
                Name           = dto.Name,
                Description    = dto.Description,
                OrganizationId = dto.OrganizationId,
                IsActive       = dto.IsActive,
                CreatedAt      = timeProvider.GetUtcNow().UtcDateTime,
            };
            await groupRepo.AddAsync(group).ConfigureAwait(false);
            await groupRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.Created(new Uri($"{prefix}/groups/{group.Id}", UriKind.Relative), null);
        }).RequireAuthorization("groups:edit");

        routes.MapPut($"{prefix}/groups/{{id}}", async (Guid id, GroupWriteDto dto, IGroupRepository groupRepo) =>
        {
            var group = await groupRepo.GetByIdAsync(id).ConfigureAwait(false);
            if (group is null) return Results.NotFound();

            group.Name           = dto.Name;
            group.Description    = dto.Description;
            group.OrganizationId = dto.OrganizationId;
            group.IsActive       = dto.IsActive;

            await groupRepo.UpdateAsync(group).ConfigureAwait(false);
            await groupRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        }).RequireAuthorization("groups:edit");
    }

    private static void MapGroupMembers(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapGet($"{prefix}/groups/{{id}}/members", async (
            Guid id, IGroupRepository groupRepo, IServiceProvider services, CancellationToken ct) =>
        {
            var members = await groupRepo.GetMembersAsync(id, ct).ConfigureAwait(false);
            return Results.Json(await SummariesAsync(members, services, ct).ConfigureAwait(false), _opts);
        }).RequireAuthorization("groups:read");

        routes.MapPost($"{prefix}/groups/{{id}}/members/{{userId}}", async (
            Guid id, Guid userId, IGroupRepository groupRepo, IGeoAuthorizationService authService) =>
        {
            var ctx = await authService.GetAuthorizationContextAsync().ConfigureAwait(false);
            await groupRepo.AddMemberAsync(id, userId, addedBy: ctx.User.Id.ToString()).ConfigureAwait(false);
            await groupRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        }).RequireAuthorization("groups:edit");

        routes.MapDelete($"{prefix}/groups/{{id}}/members/{{userId}}", async (Guid id, Guid userId, IGroupRepository groupRepo) =>
        {
            await groupRepo.RemoveMemberAsync(id, userId).ConfigureAwait(false);
            await groupRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        }).RequireAuthorization("groups:edit");
    }

    // ── Role Sync (XD01-59 Phase 2, XD01-63) ────────────────────────────────

    private static void MapRoleSyncApi(IEndpointRouteBuilder routes, string prefix)
    {
        // Authenticated-only, like /me and /policies — whether role sync is on isn't
        // sensitive, and both admin pages that ask already gate their own visibility on
        // users:read/roles:read.
        routes.MapGet($"{prefix}/rolesync/status", (IRoleAssignmentProvider roleSync) =>
            Results.Json(new RoleSyncStatusDto(roleSync is not NullRoleAssignmentProvider), _opts));

        routes.MapPost($"{prefix}/rolesync/roles/{{id}}", async (Guid id, IRoleRepository roleRepo, IRoleAssignmentProvider roleSync) =>
        {
            var role = await roleRepo.GetByIdAsync(id).ConfigureAwait(false);
            if (role is null) return Results.NotFound();

            await roleSync.RegisterRoleAsync(role).ConfigureAwait(false);
            return Results.NoContent();
        }).RequireAuthorization("roles:edit");

        routes.MapPost($"{prefix}/rolesync/users/{{externalObjectId}}/roles/{{roleName}}",
            async (string externalObjectId, string roleName, IRoleAssignmentProvider roleSync) =>
            {
                await roleSync.AssignRoleAsync(externalObjectId, roleName).ConfigureAwait(false);
                return Results.NoContent();
            }).RequireAuthorization("users:edit");

        routes.MapDelete($"{prefix}/rolesync/users/{{externalObjectId}}/roles/{{roleName}}",
            async (string externalObjectId, string roleName, IRoleAssignmentProvider roleSync) =>
            {
                await roleSync.RevokeRoleAsync(externalObjectId, roleName).ConfigureAwait(false);
                return Results.NoContent();
            }).RequireAuthorization("users:edit");

        routes.MapGet($"{prefix}/rolesync/users/{{externalObjectId}}/roles",
            async (string externalObjectId, IRoleAssignmentProvider roleSync) =>
            {
                var names = await roleSync.GetAssignedRoleNamesAsync(externalObjectId).ConfigureAwait(false);
                return Results.Json(names, _opts);
            }).RequireAuthorization("users:read");
    }
}
