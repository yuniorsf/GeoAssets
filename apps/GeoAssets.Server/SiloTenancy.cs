using System.Globalization;

namespace GeoAssets.Server;

/// <summary>
/// The organization a distributor silo's data belongs to (XD01-493): <see cref="Key"/>. With it set, every single-feature
/// write (<c>POST</c>, <c>PUT</c>, <c>DELETE /api/geoassets/features</c>) is decided on that organization — its members by
/// their permission, any other organization only through an active <c>OrganizationGrant</c> from it — and executed in
/// its data scope, so a written feature is always the owning distributor's (<see cref="SiloFeatureWrites"/>). Unset (the
/// kernel), the writes behave as before: shared (<see cref="Guid.Empty"/>) rows stay editable.
/// </summary>
/// <param name="OrganizationId">The owning organization.</param>
public sealed record SiloTenancy(Guid OrganizationId)
{
    /// <summary>The setting: the owning organization's id, blank (or absent) on a host that is not a silo.</summary>
    public const string Key = "GeoAssets:Tenancy:SiloOrganizationId";

    /// <summary>The host's silo tenancy, or null when <see cref="Key"/> is blank or absent.</summary>
    /// <exception cref="InvalidOperationException"><see cref="Key"/> is not a GUID, or is the empty GUID.</exception>
    public static SiloTenancy? Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var value = configuration[Key];
        if (string.IsNullOrWhiteSpace(value)) return null;

        if (!Guid.TryParse(value.Trim(), out var organizationId) || organizationId == Guid.Empty)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                $"{Key} must be the silo's owning organization id (a non-empty GUID), or blank on a host that is not a silo; got '{value}'."));
        }

        return new SiloTenancy(organizationId);
    }
}
