namespace GeoAssets.NeutralOperator.Server.Tests.Support;

/// <summary>The callers of the tests, by bearer token: the token alone decides who the caller is.</summary>
internal static class TestIdentities
{
    public static readonly Guid OwnerOrganization = new("a0a0a0a0-0000-4000-8000-000000000382");
    public static readonly Guid OtherOrganization = new("b0b0b0b0-0000-4000-8000-000000000382");
    public static readonly Guid OccupantOne = new("c1c1c1c1-0000-4000-8000-000000000382");
    public static readonly Guid OccupantTwo = new("c2c2c2c2-0000-4000-8000-000000000382");

    public const string ServiceCallerRole = "GeoAssets.ServiceCaller";

    private static readonly string[] _all = ["serviceorders:read", "serviceorders:create", "features:read"];

    public static IReadOnlyDictionary<string, TestIdentity> ByToken { get; } = new Dictionary<string, TestIdentity>(StringComparer.Ordinal)
    {
        ["owner-admin"] = new(new Guid("00000000-0000-4000-8000-000000000a01"), OwnerOrganization, ["Administrator"], _all),
        ["owner-reader"] = new(new Guid("00000000-0000-4000-8000-000000000a02"), OwnerOrganization, [], ["serviceorders:read"]),
        ["outsider-admin"] = new(new Guid("00000000-0000-4000-8000-000000000b01"), OtherOrganization, ["Administrator"], _all),
        // XD01-409: a member of the other organization with no home role, who may hold a role on the owner organization.
        ["contractor"] = new(new Guid("00000000-0000-4000-8000-000000000b02"), OtherOrganization, [], ["serviceorders:read"]),
        // XD01-565: a member of the owner organization whose token, like an Entra CIAM token, names no organization.
        ["member-admin"] = new(new Guid("00000000-0000-4000-8000-000000000a03"), OwnerOrganization, ["Administrator"], _all) { TokenOrganizationId = Guid.Empty },
        // XD01-565: a token naming the owner organization for a user the kernel records in the other one — once as a kernel that
        // maps the token's organization claim sees it (it refuses the token), once as one that does not (only this host reads it).
        ["mismatched-admin"] = new(new Guid("00000000-0000-4000-8000-000000000b03"), OtherOrganization, ["Administrator"], _all) { TokenOrganizationId = OwnerOrganization, KernelRefusesAsMismatched = true },
        ["claimed-elsewhere-admin"] = new(new Guid("00000000-0000-4000-8000-000000000b04"), OtherOrganization, ["Administrator"], _all) { TokenOrganizationId = OwnerOrganization },
        // XD01-565: app-only GeoAssets.ServiceCaller tokens, one naming the owner organization and one naming none — each a
        // principal the kernel would record in the other organization, were it asked.
        ["service-caller"] = new(new Guid("00000000-0000-4000-8000-000000000c01"), OtherOrganization, [], []) { TokenOrganizationId = Guid.Empty, AppRoles = [ServiceCallerRole] },
        ["service-caller-owner"] = new(new Guid("00000000-0000-4000-8000-000000000c02"), OtherOrganization, [], []) { TokenOrganizationId = OwnerOrganization, AppRoles = [ServiceCallerRole] },
    };
}
