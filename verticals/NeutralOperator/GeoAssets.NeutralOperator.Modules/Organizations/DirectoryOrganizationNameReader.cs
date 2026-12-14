using GeoAssets.Identity.Directory;
using GeoAssets.NeutralOperator.Application.Organizations;

namespace GeoAssets.NeutralOperator.Modules.Organizations;

/// <summary>
/// The module's <see cref="IOrganizationNameReader"/> (XD01-683): the host's <see cref="IIdentityDisplayNameDirectory"/>
/// — on <c>NeutralOperator.Server</c> the kernel's <c>POST /api/identity/display-names</c> — asked for the organizations
/// only, in one lookup (one per <see cref="IdentityDisplayNameRequest.MaxIds"/> ids beyond that), none for an empty
/// input. A directory that cannot answer leaves the names unresolved.
/// </summary>
public sealed class DirectoryOrganizationNameReader : IOrganizationNameReader
{
    private readonly IIdentityDisplayNameDirectory _directory;

    public DirectoryOrganizationNameReader(IIdentityDisplayNameDirectory directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        _directory = directory;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, string>> GetNamesAsync(
        IReadOnlyCollection<Guid> organizationIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(organizationIds);

        var names = await _directory
            .ResolveDistinctAsync([], organizationIds.Select(id => (Guid?)id), ct)
            .ConfigureAwait(false);
        return names.Organizations;
    }
}
