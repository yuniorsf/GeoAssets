namespace GeoAssets.Server.Tests.SiloWrites;

/// <summary>A test caller's identity record: its organization, home permissions and permissions held on other organizations.</summary>
internal sealed record SiloCaller(
    Guid? OrganizationId,
    IReadOnlyList<string> Permissions,
    IReadOnlyDictionary<Guid, IReadOnlyList<string>>? ScopedPermissions = null);
