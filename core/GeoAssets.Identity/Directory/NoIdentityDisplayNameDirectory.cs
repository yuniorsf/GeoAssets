namespace GeoAssets.Identity.Directory;

/// <summary>
/// The directory of a host that cannot resolve identities (XD01-682): always <see cref="IdentityDisplayNames.Empty"/>,
/// so the display fields stay <see langword="null"/>.
/// </summary>
public sealed class NoIdentityDisplayNameDirectory : IIdentityDisplayNameDirectory
{
    /// <inheritdoc />
    public Task<IdentityDisplayNames> ResolveAsync(IdentityDisplayNameRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(IdentityDisplayNames.Empty);
    }
}
