namespace GeoAssets.NeutralOperator.Application.Organizations;

/// <summary>
/// The <see cref="IOrganizationNameReader"/> of a composition that cannot resolve organizations (XD01-683): always an
/// empty map, so the display fields stay unresolved.
/// </summary>
public sealed class NoOrganizationNameReader : IOrganizationNameReader
{
    private static readonly IReadOnlyDictionary<Guid, string> _empty = new Dictionary<Guid, string>();

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Guid, string>> GetNamesAsync(IReadOnlyCollection<Guid> organizationIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(organizationIds);
        return Task.FromResult(_empty);
    }
}
