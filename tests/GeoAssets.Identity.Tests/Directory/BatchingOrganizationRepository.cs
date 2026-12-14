using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;

namespace GeoAssets.Identity.Tests.Directory;

/// <summary>An <see cref="InMemoryOrganizationRepository"/> that reads many organizations in one counted <see cref="GetByIdsAsync"/> call.</summary>
internal sealed class BatchingOrganizationRepository(params Organization[] organizations)
    : InMemoryOrganizationRepository(organizations), IOrganizationRepository
{
    public List<IReadOnlyCollection<Guid>> BatchReads { get; } = [];

    public Task<IReadOnlyList<Organization>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        BatchReads.Add([.. ids]);
        return Task.FromResult<IReadOnlyList<Organization>>([.. Organizations.Where(o => ids.Contains(o.Id))]);
    }
}
