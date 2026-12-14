using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;

namespace GeoAssets.Identity.Directory;

/// <summary>
/// Resolves display names from the identity store itself (XD01-682) — the kernel's directory: the user ids that are
/// GUIDs in one <see cref="IUserRepository.GetByIdsAsync"/>, the ones that are e-mails (no GUID, an <c>@</c> — how a scoped
/// role's assigner and an administrator's grant name their author) in one <see cref="IUserRepository.GetByEmailsAsync"/>,
/// any other id (e.g. <c>bss-webhook</c> or an agent's) skipped; the non-empty organization ids in one
/// <see cref="IOrganizationRepository.GetByIdsAsync"/>. Nothing of a kind to resolve reads nothing of it. A user's name is
/// its display name, else its e-mail, else it is left out; each is keyed by the id exactly as it was asked for.
/// </summary>
public sealed class RepositoryIdentityDisplayNameDirectory(IUserRepository users, IOrganizationRepository organizations)
    : IIdentityDisplayNameDirectory
{
    /// <inheritdoc />
    public async Task<IdentityDisplayNames> ResolveAsync(IdentityDisplayNameRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var byId = new Dictionary<Guid, List<string>>();
        var byEmail = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var userId in request.UserIds ?? [])
        {
            if (string.IsNullOrWhiteSpace(userId))
                continue;

            if (Guid.TryParse(userId, out var id))
            {
                if (id != Guid.Empty)
                    Spellings(byId, id).Add(userId);
            }
            else if (userId.Contains('@', StringComparison.Ordinal))
            {
                Spellings(byEmail, userId.Trim()).Add(userId);
            }
        }

        var userNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (byId.Count > 0)
        {
            foreach (var user in await users.GetByIdsAsync([.. byId.Keys], ct).ConfigureAwait(false))
                Name(userNames, user, byId.GetValueOrDefault(user.Id));
        }

        if (byEmail.Count > 0)
        {
            foreach (var user in await users.GetByEmailsAsync([.. byEmail.Keys], ct).ConfigureAwait(false))
                Name(userNames, user, string.IsNullOrWhiteSpace(user.Email) ? null : byEmail.GetValueOrDefault(user.Email.Trim()));
        }

        var organizationIds = (request.OrganizationIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList();
        var organizationNames = new Dictionary<Guid, string>();
        if (organizationIds.Count > 0)
        {
            var found = await organizations.GetByIdsAsync(organizationIds, ct).ConfigureAwait(false);
            foreach (var organization in found)
            {
                if (!string.IsNullOrWhiteSpace(organization.Name))
                    organizationNames[organization.Id] = organization.Name;
            }
        }

        return userNames.Count == 0 && organizationNames.Count == 0
            ? IdentityDisplayNames.Empty
            : new IdentityDisplayNames(userNames, organizationNames);
    }

    private static List<string> Spellings<TKey>(Dictionary<TKey, List<string>> spellings, TKey key)
        where TKey : notnull
    {
        if (!spellings.TryGetValue(key, out var list))
            spellings[key] = list = [];

        return list;
    }

    private static void Name(Dictionary<string, string> names, AppUser user, List<string>? spellings)
    {
        var name = !string.IsNullOrWhiteSpace(user.DisplayName) ? user.DisplayName
            : !string.IsNullOrWhiteSpace(user.Email) ? user.Email
            : null;
        if (name is null || spellings is null)
            return;

        foreach (var spelling in spellings)
            names[spelling] = name;
    }
}
