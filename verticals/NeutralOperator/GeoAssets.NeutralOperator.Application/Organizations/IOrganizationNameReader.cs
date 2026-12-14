namespace GeoAssets.NeutralOperator.Application.Organizations;

/// <summary>
/// Resolves organization ids to their names for the vertical's read models (XD01-683), so a pole's owner and occupants
/// and a shared-use order's recipients are shown by name instead of by raw id. The module's adapter asks the kernel's
/// identity directory; a composition without one uses <see cref="NoOrganizationNameReader"/>.
/// </summary>
public interface IOrganizationNameReader
{
    /// <summary>
    /// Resolves <paramref name="organizationIds"/> in one batch. An unknown id, and <see cref="Guid.Empty"/>, is absent
    /// from the answer; an empty input answers an empty map without a lookup.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> GetNamesAsync(IReadOnlyCollection<Guid> organizationIds, CancellationToken ct = default);
}
