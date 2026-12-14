using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GeoAssets.Identity.Authorization.EFCore.Repositories;

public sealed class EFOrganizationRepository(GeoIdentityDbContext db) : IOrganizationRepository
{
    public Task<Organization?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => db.Organizations.Include(o => o.Users)
                           .FirstOrDefaultAsync(o => o.Id == id, ct);

    public Task<Organization?> GetBySlugAsync(string slug, CancellationToken ct = default)
        => db.Organizations.FirstOrDefaultAsync(o => o.Slug == slug, ct);

    public async Task<IReadOnlyList<Organization>> GetAllAsync(CancellationToken ct = default)
        => await db.Organizations.ToListAsync(ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<Organization>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
            return [];

        var distinct = ids.Distinct().ToList();
        return await db.Organizations.AsNoTracking().Where(o => distinct.Contains(o.Id)).ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AppUser>> GetUsersAsync(Guid organizationId, CancellationToken ct = default)
        => await db.Users.Where(u => u.OrganizationId == organizationId).ToListAsync(ct).ConfigureAwait(false);

    public async Task AddAsync(Organization organization, CancellationToken ct = default)
        => await db.Organizations.AddAsync(organization, ct).ConfigureAwait(false);

    public Task UpdateAsync(Organization organization, CancellationToken ct = default)
    {
        db.Organizations.Update(organization);
        return Task.CompletedTask;
    }

    public Task SaveChangesAsync(CancellationToken ct = default)
        => db.SaveChangesAsync(ct);
}
