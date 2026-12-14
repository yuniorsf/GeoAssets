using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;

namespace GeoAssets.Identity.Tests.Directory;

/// <summary>
/// An <see cref="IOrganizationRepository"/> over a fixed set of organizations that counts its by-id reads (XD01-682); like
/// <see cref="InMemoryUserRepository"/> it leaves <see cref="IOrganizationRepository.GetByIdsAsync"/> to the interface's default.
/// </summary>
internal class InMemoryOrganizationRepository(params Organization[] organizations) : IOrganizationRepository
{
    public List<Guid> ByIdReads { get; } = [];

    public Task<Organization?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        ByIdReads.Add(id);
        return Task.FromResult(organizations.FirstOrDefault(o => o.Id == id));
    }

    protected IReadOnlyList<Organization> Organizations => organizations;

    public Task<Organization?> GetBySlugAsync(string slug, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<Organization>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<AppUser>> GetUsersAsync(Guid organizationId, CancellationToken ct = default) => throw new NotSupportedException();
    public Task AddAsync(Organization organization, CancellationToken ct = default) => throw new NotSupportedException();
    public Task UpdateAsync(Organization organization, CancellationToken ct = default) => throw new NotSupportedException();
    public Task SaveChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
}
