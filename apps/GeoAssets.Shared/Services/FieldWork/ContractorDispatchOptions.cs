using GeoAssets.Core.Services;
using GeoAssets.Identity.Authorization.Services;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-650: who a field-work order of <c>orderTypeId</c> may be dispatched to — the contractors holding an active grant
/// <c>organizationId</c> issued for service orders of that type (the grants Contractor access lists, matched as the
/// dispatch route matches them, <see cref="OrganizationGrantMatching"/>), each with its active users who have signed in at
/// least once (<see cref="ContractedUserDto.ExternalObjectId"/>, what the order is assigned to). The server still decides:
/// a grant revoked meanwhile, or grants of different scopes, come back as the dispatch's refusals.
/// </summary>
public static class ContractorDispatchOptions
{
    private const string ServiceOrderResourceType = "ServiceOrder";

    public static IReadOnlyList<ContractorDispatchOption> Build(
        Guid organizationId, string orderTypeId, IEnumerable<OrganizationGrantDto> issuedGrants, IEnumerable<ContractedUserDto> contractedUsers)
    {
        ArgumentException.ThrowIfNullOrEmpty(orderTypeId);
        ArgumentNullException.ThrowIfNull(issuedGrants);
        ArgumentNullException.ThrowIfNull(contractedUsers);

        var contractors = issuedGrants
            .Where(g => g.IsActive
                && g.GranteeOrganizationId != organizationId
                && OrganizationGrantMatching.CoversResourceType(g.ResourceType, ServiceOrderResourceType)
                && OrganizationGrantMatching.CoversOrderType(g.OrderTypeIds, orderTypeId))
            .Select(g => g.GranteeOrganizationId)
            .ToHashSet();
        var users = contractedUsers.Where(u => contractors.Contains(u.OrganizationId)).ToList();

        return [.. contractors
            .Select(id => new ContractorDispatchOption(
                id,
                users.Find(u => u.OrganizationId == id && !string.IsNullOrWhiteSpace(u.OrganizationName))?.OrganizationName ?? id.ToString(),
                [.. users
                    .Where(u => u.OrganizationId == id && !string.IsNullOrWhiteSpace(u.ExternalObjectId))
                    .Select(u => new TechnicianOption(u.ExternalObjectId!, u.DisplayName, u.Email))
                    .OrderBy(t => t.DisplayName, StringComparer.CurrentCultureIgnoreCase)]))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
}
