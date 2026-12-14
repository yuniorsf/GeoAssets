namespace GeoAssets.Identity.Directory;

/// <summary>
/// Resolves the user and organization ids a response carries to human-readable names, all in one lookup (XD01-682), so
/// a list never reads them one by one. The kernel resolves them from its identity store
/// (<see cref="RepositoryIdentityDisplayNameDirectory"/>), a vertical host through the kernel's
/// <c>POST /api/identity/display-names</c>; a host without either uses <see cref="NoIdentityDisplayNameDirectory"/>.
/// </summary>
public interface IIdentityDisplayNameDirectory
{
    /// <summary>
    /// Resolves <paramref name="request"/>'s ids; an id it cannot resolve is left out of the answer. Never throws for an
    /// unknown id.
    /// </summary>
    Task<IdentityDisplayNames> ResolveAsync(IdentityDisplayNameRequest request, CancellationToken ct = default);
}
