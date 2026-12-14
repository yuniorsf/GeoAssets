using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;

namespace GeoAssets.Identity.Tests.Directory;

/// <summary>
/// An <see cref="IUserRepository"/> over a fixed set of users that counts its by-id and by-email reads (XD01-682). It does not implement
/// <see cref="IUserRepository.GetByIdsAsync"/>, and the same for <see cref="IUserRepository.GetByEmailsAsync"/>, so the interfaces' defaults — one read per distinct id or email — run;
/// <see cref="BatchingUserRepository"/> overrides it with a single counted read.
/// </summary>
internal class InMemoryUserRepository(params AppUser[] users) : IUserRepository
{
    public List<Guid> ByIdReads { get; } = [];

    public Task<AppUser?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        ByIdReads.Add(id);
        return Task.FromResult(users.FirstOrDefault(u => u.Id == id));
    }

    protected IReadOnlyList<AppUser> Users => users;

    public Task<AppUser?> GetByExternalObjectIdAsync(string oid, CancellationToken ct = default) => throw new NotSupportedException();
    public List<string> ByEmailReads { get; } = [];

    public Task<AppUser?> GetByEmailAsync(string email, CancellationToken ct = default)
    {
        ByEmailReads.Add(email);
        return Task.FromResult(users.FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase)));
    }

    public Task<IReadOnlyList<AppUser>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<AppUser>> GetByRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<AppUser>> GetByOrganizationAsync(Guid organizationId, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<AppRole>> GetRolesAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<AppPermission>> GetEffectivePermissionsAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
    public Task AddAsync(AppUser user, CancellationToken ct = default) => throw new NotSupportedException();
    public Task UpdateAsync(AppUser user, CancellationToken ct = default) => throw new NotSupportedException();
    public Task AssignRoleAsync(Guid userId, Guid roleId, string? assignedBy = null, CancellationToken ct = default) => throw new NotSupportedException();
    public Task RemoveRoleAsync(Guid userId, Guid roleId, CancellationToken ct = default) => throw new NotSupportedException();
    public Task AssignRoleOnOrganizationAsync(Guid userId, Guid roleId, Guid organizationId, string? assignedBy = null, CancellationToken ct = default) => throw new NotSupportedException();
    public Task RemoveRoleOnOrganizationAsync(Guid userId, Guid roleId, Guid organizationId, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<UserRole>> GetScopedRoleAssignmentsAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<UserRole>> GetRoleAssignmentsOnOrganizationAsync(Guid organizationId, CancellationToken ct = default) => throw new NotSupportedException();
    public Task SaveChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
}
