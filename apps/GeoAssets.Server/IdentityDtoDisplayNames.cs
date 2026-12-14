using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Identity.Directory;

namespace GeoAssets.Server;

/// <summary>
/// Fills the display fields of the identity wire shapes the kernel's routes answer with (XD01-682) — the names of the
/// organizations and users they carry ids of — through one <see cref="IIdentityDisplayNameDirectory"/> lookup per response
/// (<see cref="IdentityDisplayNameDirectoryExtensions.ResolveDistinctAsync"/>). The kernel's directory is
/// <see cref="RepositoryIdentityDisplayNameDirectory"/>; a host that registers none resolves through its own identity
/// repositories (<see cref="DirectoryOf"/>). Nothing here is stored.
/// </summary>
public static class IdentityDtoDisplayNames
{
    /// <summary>
    /// The registered <see cref="IIdentityDisplayNameDirectory"/>; else a <see cref="RepositoryIdentityDisplayNameDirectory"/>
    /// over the registered user and organization repositories; else <see cref="NoIdentityDisplayNameDirectory"/>.
    /// </summary>
    public static IIdentityDisplayNameDirectory DirectoryOf(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.GetService<IIdentityDisplayNameDirectory>() is { } directory)
            return directory;

        return services.GetService<IUserRepository>() is { } users && services.GetService<IOrganizationRepository>() is { } organizations
            ? new RepositoryIdentityDisplayNameDirectory(users, organizations)
            : new NoIdentityDisplayNameDirectory();
    }

    /// <summary>The grants with their organizations' names and their granter's display name.</summary>
    public static async Task<IReadOnlyList<OrganizationGrantDto>> WithNamesAsync(
        IReadOnlyList<OrganizationGrantDto> grants, IIdentityDisplayNameDirectory directory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(directory);

        var names = await directory.ResolveDistinctAsync(
            grants.Select(g => g.GrantedBy),
            grants.SelectMany(g => new Guid?[] { g.GranteeOrganizationId, g.ResourceOrganizationId }),
            ct).ConfigureAwait(false);

        return [.. grants.Select(g => g with
        {
            GranteeOrganizationName = names.OrganizationName(g.GranteeOrganizationId),
            ResourceOrganizationName = names.OrganizationName(g.ResourceOrganizationId),
            GrantedByDisplayName = names.UserName(g.GrantedBy),
        })];
    }

    /// <summary>The grant with its organizations' names and its granter's display name.</summary>
    public static async Task<OrganizationGrantDto> WithNamesAsync(
        OrganizationGrantDto grant, IIdentityDisplayNameDirectory directory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return (await WithNamesAsync([grant], directory, ct).ConfigureAwait(false))[0];
    }

    /// <summary>The assignments with their assigner's display name.</summary>
    public static async Task<IReadOnlyList<ScopedRoleAssignmentDto>> WithNamesAsync(
        IReadOnlyList<ScopedRoleAssignmentDto> assignments, IIdentityDisplayNameDirectory directory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(directory);

        var names = await directory.ResolveDistinctAsync(assignments.Select(a => a.AssignedBy), [], ct).ConfigureAwait(false);
        return [.. assignments.Select(a => a with { AssignedByDisplayName = names.UserName(a.AssignedBy) })];
    }

    /// <summary>The users with their organizations' names.</summary>
    public static async Task<IReadOnlyList<UserSummaryDto>> WithNamesAsync(
        IReadOnlyList<UserSummaryDto> users, IIdentityDisplayNameDirectory directory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(directory);

        var names = await directory.ResolveDistinctAsync([], users.Select(u => u.OrganizationId), ct).ConfigureAwait(false);
        return [.. users.Select(u => u with { OrganizationName = names.OrganizationName(u.OrganizationId) })];
    }

    /// <summary>The user with its organization's name.</summary>
    public static async Task<UserDetailDto> WithNamesAsync(
        UserDetailDto user, IIdentityDisplayNameDirectory directory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(directory);

        var names = await directory.ResolveDistinctAsync([], [user.OrganizationId], ct).ConfigureAwait(false);
        return user with { OrganizationName = names.OrganizationName(user.OrganizationId) };
    }

    /// <summary>The invitations with their inviter's display name.</summary>
    public static async Task<IReadOnlyList<PendingInvitationDto>> WithNamesAsync(
        IReadOnlyList<PendingInvitationDto> invitations, IIdentityDisplayNameDirectory directory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(invitations);
        ArgumentNullException.ThrowIfNull(directory);

        var names = await directory
            .ResolveDistinctAsync(invitations.Select(i => (string?)i.InvitedByUserId.ToString()), [], ct)
            .ConfigureAwait(false);
        return [.. invitations.Select(i => i with { InvitedByDisplayName = names.UserName(i.InvitedByUserId.ToString()) })];
    }
}
