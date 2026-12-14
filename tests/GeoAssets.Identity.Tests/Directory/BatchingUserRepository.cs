using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;

namespace GeoAssets.Identity.Tests.Directory;

/// <summary>An <see cref="InMemoryUserRepository"/> that reads many users in one counted <see cref="GetByIdsAsync"/> or <see cref="GetByEmailsAsync"/> call.</summary>
internal sealed class BatchingUserRepository(params AppUser[] users) : InMemoryUserRepository(users), IUserRepository
{
    public List<IReadOnlyCollection<Guid>> BatchReads { get; } = [];

    public Task<IReadOnlyList<AppUser>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        BatchReads.Add([.. ids]);
        return Task.FromResult<IReadOnlyList<AppUser>>([.. Users.Where(u => ids.Contains(u.Id))]);
    }

    public List<IReadOnlyCollection<string>> EmailBatchReads { get; } = [];

    public Task<IReadOnlyList<AppUser>> GetByEmailsAsync(IReadOnlyCollection<string> emails, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        EmailBatchReads.Add([.. emails]);
        return Task.FromResult<IReadOnlyList<AppUser>>(
            [.. Users.Where(u => emails.Contains(u.Email, StringComparer.OrdinalIgnoreCase))]);
    }
}
