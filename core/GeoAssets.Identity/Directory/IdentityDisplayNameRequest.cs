namespace GeoAssets.Identity.Directory;

/// <summary>
/// The identities one response names (XD01-682): the user ids as the records hold them (an <c>AppUser.Id</c>, or a
/// literal such as <c>bss-webhook</c> that names no user) and the organization ids, resolved together by
/// <see cref="IIdentityDisplayNameDirectory.ResolveAsync"/>. Each collection holds at most <see cref="MaxIds"/> ids.
/// </summary>
public sealed record IdentityDisplayNameRequest(IReadOnlyCollection<string> UserIds, IReadOnlyCollection<Guid> OrganizationIds)
{
    /// <summary>The most ids either collection may hold in one request.</summary>
    public const int MaxIds = 500;
}
