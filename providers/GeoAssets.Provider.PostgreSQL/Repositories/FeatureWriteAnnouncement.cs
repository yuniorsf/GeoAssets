namespace GeoAssets.Provider.PostgreSQL.Repositories;

/// <summary>
/// A committed feature write, as one kernel replica announces it to the others over the GeoAssets database (XD01-508):
/// the announcing replica (<see cref="Origin"/>, so it skips its own), the scope written (<see cref="OrganizationId"/>;
/// <see cref="Guid.Empty"/> = the shared, organization-less features) and what in it (<see cref="Extent"/>: the
/// <see cref="FeatureIds"/>, the whole scope, or unknown). Encoded by <see cref="FeatureWriteNotifications"/>.
/// </summary>
public sealed record FeatureWriteAnnouncement(string Origin, Guid OrganizationId, FeatureWriteExtent Extent, IReadOnlyList<string> FeatureIds)
{
    /// <summary>The features <paramref name="featureIds"/> of <paramref name="organizationId"/>'s scope (distinct, in order).</summary>
    public static FeatureWriteAnnouncement ForFeatures(string origin, Guid organizationId, IEnumerable<string> featureIds)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(featureIds);
        return new(origin, organizationId, FeatureWriteExtent.Features, [.. featureIds.Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>The whole of <paramref name="organizationId"/>'s scope.</summary>
    public static FeatureWriteAnnouncement ForScope(string origin, Guid organizationId)
    {
        ArgumentNullException.ThrowIfNull(origin);
        return new(origin, organizationId, FeatureWriteExtent.Scope, []);
    }

    /// <summary>A write of unknown scope (an unreadable payload): every loaded cache is stale.</summary>
    public static FeatureWriteAnnouncement Unknown(string origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        return new(origin, Guid.Empty, FeatureWriteExtent.Unknown, []);
    }
}
