using GeoAssets.Identity.Authorization.Models;

namespace GeoAssets.Identity.Authorization.Repositories;

/// <summary>
/// Persistence abstraction for <see cref="AppUser"/>.
/// Swap implementations (EF Core, Dapper, remote API) via DI.
/// </summary>
public interface IUserRepository
{
    Task<AppUser?>                  GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<AppUser?>                  GetByExternalObjectIdAsync(string oid, CancellationToken ct = default);
    Task<AppUser?>                  GetByEmailAsync(string email, CancellationToken ct = default);
    Task<IReadOnlyList<AppUser>>    GetAllAsync(CancellationToken ct = default);
    Task<IReadOnlyList<AppUser>>    GetByRoleAsync(string roleName, CancellationToken ct = default);
    Task<IReadOnlyList<AppUser>>    GetByOrganizationAsync(Guid organizationId, CancellationToken ct = default);

    /// <summary>
    /// Returns the users with the given ids in one read (XD01-682): duplicates are read once, unknown ids are simply
    /// absent and an empty <paramref name="ids"/> answers an empty list without a read. The default reads each distinct
    /// id through <see cref="GetByIdAsync"/>; a store that can read them together overrides it.
    /// </summary>
    async Task<IReadOnlyList<AppUser>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var users = new List<AppUser>();
        foreach (var id in ids.Distinct())
        {
            var user = await GetByIdAsync(id, ct).ConfigureAwait(false);
            if (user is not null)
                users.Add(user);
        }

        return users;
    }

    /// <summary>
    /// Returns the users with the given e-mails in one read (XD01-682) — how a display name is found for a record that
    /// names its author by e-mail: blank e-mails are skipped, duplicates (ignoring case) read once, unknown ones simply
    /// absent, and nothing left answers an empty list without a read. The default reads each distinct e-mail through
    /// <see cref="GetByEmailAsync"/>; a store that can read them together overrides it.
    /// </summary>
    async Task<IReadOnlyList<AppUser>> GetByEmailsAsync(IReadOnlyCollection<string> emails, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(emails);
        var users = new List<AppUser>();
        foreach (var email in emails.Where(e => !string.IsNullOrWhiteSpace(e)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var user = await GetByEmailAsync(email, ct).ConfigureAwait(false);
            if (user is not null)
                users.Add(user);
        }

        return users;
    }

    /// <summary>Returns the roles assigned to the user in their home organization.</summary>
    Task<IReadOnlyList<AppRole>>      GetRolesAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Returns the union of permissions from the roles assigned to the user in their home organization.</summary>
    Task<IReadOnlyList<AppPermission>> GetEffectivePermissionsAsync(Guid userId, CancellationToken ct = default);

    Task AddAsync(AppUser user, CancellationToken ct = default);
    Task UpdateAsync(AppUser user, CancellationToken ct = default);

    /// <summary>
    /// Adds and saves <paramref name="user"/>, provisioned just in time on its first request. When a concurrent first
    /// request already provisioned the same <see cref="AppUser.ExternalObjectId"/>, returns that stored user instead of
    /// failing (XD01-475). The default only adds and saves, for a repository without concurrent writers.
    /// </summary>
    async Task<AppUser> ProvisionAsync(AppUser user, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        await AddAsync(user, ct).ConfigureAwait(false);
        await SaveChangesAsync(ct).ConfigureAwait(false);
        return user;
    }

    Task AssignRoleAsync(Guid userId, Guid roleId, string? assignedBy = null, CancellationToken ct = default);
    Task RemoveRoleAsync(Guid userId, Guid roleId, CancellationToken ct = default);

    // ── Organization-scoped assignments (XD01-325) ────────────────────────────

    /// <summary>
    /// Gives the user the role on <paramref name="organizationId"/>, independently of any
    /// home-scoped assignment of the same role. Assigning the same (user, role, organization)
    /// again is a no-op.
    /// </summary>
    Task AssignRoleOnOrganizationAsync(Guid userId, Guid roleId, Guid organizationId, string? assignedBy = null, CancellationToken ct = default);

    /// <summary>Revokes the role the user holds on <paramref name="organizationId"/>, leaving every other scope untouched.</summary>
    Task RemoveRoleOnOrganizationAsync(Guid userId, Guid roleId, Guid organizationId, CancellationToken ct = default);

    /// <summary>
    /// Returns the user's organization-scoped assignments (never the home-scoped ones), each with
    /// its <see cref="UserRole.Role"/> and that role's permissions loaded.
    /// </summary>
    Task<IReadOnlyList<UserRole>> GetScopedRoleAssignmentsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Returns the assignments scoped to <paramref name="organizationId"/>, each with its
    /// <see cref="UserRole.User"/> and <see cref="UserRole.Role"/> loaded.
    /// </summary>
    Task<IReadOnlyList<UserRole>> GetRoleAssignmentsOnOrganizationAsync(Guid organizationId, CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}
