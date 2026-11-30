using System.Collections.Concurrent;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Identity.Authorization.Services;

namespace GeoAssets.Server.Tests.SiloWrites;

/// <summary>
/// The silo host's grants, read from <see cref="Grants"/> — every read the kernel makes (the access decision, the tile
/// scope, a write's grantees) answers the active, unexpired ones a test added. Writes are not used by these tests.
/// </summary>
internal sealed class SiloGrantRepository : IOrganizationGrantRepository
{
    public static ConcurrentDictionary<Guid, OrganizationGrant> Grants { get; } = new();

    public static OrganizationGrant Add(OrganizationGrant grant)
    {
        Grants[grant.Id] = grant;
        return grant;
    }

    private static IEnumerable<OrganizationGrant> Active =>
        Grants.Values.Where(g => g.IsActive && (g.ExpiresAt is null || g.ExpiresAt > TimeProvider.System.GetUtcNow().UtcDateTime));

    public Task<OrganizationGrant?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(Grants.TryGetValue(id, out var grant) ? grant : null);

    public Task<IReadOnlyList<OrganizationGrant>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<OrganizationGrant>>([.. Grants.Values]);

    public Task<IReadOnlyList<OrganizationGrant>> GetActiveGrantsAsync(
        Guid granteeOrganizationId, Guid resourceOrganizationId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<OrganizationGrant>>(
            [.. Active.Where(g => g.GranteeOrganizationId == granteeOrganizationId && g.ResourceOrganizationId == resourceOrganizationId)]);

    public Task<IReadOnlyList<OrganizationGrant>> GetActiveGrantsForGranteeAsync(Guid granteeOrganizationId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<OrganizationGrant>>([.. Active.Where(g => g.GranteeOrganizationId == granteeOrganizationId)]);

    public Task<OrganizationGrant?> FindActiveGrantByKeyAsync(OrganizationGrantKey key, CancellationToken ct = default) => throw new NotSupportedException();
    public Task AddAsync(OrganizationGrant grant, CancellationToken ct = default) => throw new NotSupportedException();
    public Task UpdateAsync(OrganizationGrant grant, CancellationToken ct = default) => throw new NotSupportedException();
    public Task SaveChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<OrganizationGrantSyncEntry>> GetSyncBatchAsync(long afterSequence, int take, CancellationToken ct = default) => throw new NotSupportedException();
}
