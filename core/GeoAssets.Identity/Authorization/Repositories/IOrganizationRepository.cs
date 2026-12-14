using GeoAssets.Identity.Authorization.Models;

namespace GeoAssets.Identity.Authorization.Repositories;

/// <summary>
/// Persistence abstraction for <see cref="Organization"/>.
/// </summary>
public interface IOrganizationRepository
{
    Task<Organization?>                  GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Organization?>                  GetBySlugAsync(string slug, CancellationToken ct = default);
    Task<IReadOnlyList<Organization>>    GetAllAsync(CancellationToken ct = default);

    /// <summary>
    /// Returns the organizations with the given ids in one read (XD01-682): duplicates are read once, unknown ids are
    /// simply absent and an empty <paramref name="ids"/> answers an empty list without a read. The default reads each
    /// distinct id through <see cref="GetByIdAsync"/>; a store that can read them together overrides it.
    /// </summary>
    async Task<IReadOnlyList<Organization>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var organizations = new List<Organization>();
        foreach (var id in ids.Distinct())
        {
            var organization = await GetByIdAsync(id, ct).ConfigureAwait(false);
            if (organization is not null)
                organizations.Add(organization);
        }

        return organizations;
    }

    /// <summary>Returns all users that belong to the given organization.</summary>
    Task<IReadOnlyList<AppUser>>         GetUsersAsync(Guid organizationId, CancellationToken ct = default);

    Task AddAsync(Organization organization, CancellationToken ct = default);
    Task UpdateAsync(Organization organization, CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}
