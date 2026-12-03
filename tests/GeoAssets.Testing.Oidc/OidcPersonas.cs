namespace GeoAssets.Testing.Oidc;

/// <summary>
/// The shared test personas (XD01-526) — the same names and claims the Compose stack's <c>oidc-server-mock</c> will seed
/// (XD01-531/533). Roles are the kernel's seeded role names (<c>GeoIdentitySeeder</c>), so a token's <c>roles</c> resolve to
/// the seeded permissions; organization ids are fixed so a stack can seed matching records.
/// </summary>
public static class OidcPersonas
{
    public const string AccessScope = "access_as_user";
    public const string ServiceCallerRole = "GeoAssets.ServiceCaller";

    public static readonly Guid CemarOrganizationId = new("c0000000-0000-4000-8000-000000000526");
    public static readonly Guid CoelbaOrganizationId = new("c1000000-0000-4000-8000-000000000526");
    public static readonly Guid NeutralOperatorOrganizationId = new("c2000000-0000-4000-8000-000000000526");
    public static readonly Guid FieldServiceContractorOrganizationId = new("c3000000-0000-4000-8000-000000000526");

    public const string CemarTenantDomain = "cemar.local";
    public const string CoelbaTenantDomain = "coelba.local";

    /// <summary>The kernel's administrator: every permission, no organization (the shared catalog).</summary>
    public static readonly OidcPersona KernelAdmin = User(
        "kernel-admin", "a0000000-0000-4000-8000-000000000526", "Kernel Admin", "kernel.admin@geoassets.test",
        organizationId: null, tenantDomain: null, ["Administrator"], OidcAudiences.Kernel);

    /// <summary>An operator of the CEMAR distributor (its silo, <see cref="CemarTenantDomain"/>).</summary>
    public static readonly OidcPersona CemarOperator = User(
        "cemar-operator", "a1000000-0000-4000-8000-000000000526", "CEMAR Operator", "operator@cemar.test",
        CemarOrganizationId, CemarTenantDomain, ["Supervisor"], OidcAudiences.Kernel);

    /// <summary>An operator of the COELBA distributor (its silo, <see cref="CoelbaTenantDomain"/>).</summary>
    public static readonly OidcPersona CoelbaOperator = User(
        "coelba-operator", "a2000000-0000-4000-8000-000000000526", "COELBA Operator", "operator@coelba.test",
        CoelbaOrganizationId, CoelbaTenantDomain, ["Supervisor"], OidcAudiences.Kernel);

    /// <summary>A reviewer of the NeutralOperator vertical, calling its own API.</summary>
    public static readonly OidcPersona NeutralOperatorReviewer = User(
        "neutral-operator-reviewer", "a3000000-0000-4000-8000-000000000526", "NeutralOperator Reviewer", "reviewer@neutral-operator.test",
        NeutralOperatorOrganizationId, tenantDomain: null, ["Supervisor"], OidcAudiences.NeutralOperator);

    /// <summary>A FieldService contractor's technician, calling the FieldService API.</summary>
    public static readonly OidcPersona FieldServiceContractor = User(
        "field-service-contractor", "a4000000-0000-4000-8000-000000000526", "FieldService Contractor", "technician@contractor.test",
        FieldServiceContractorOrganizationId, tenantDomain: null, ["FieldTechnician"], OidcAudiences.FieldService);

    /// <summary>Signed in, but with no role: authenticated, permitted nothing.</summary>
    public static readonly OidcPersona UnauthorizedCaller = User(
        "unauthorized-caller", "a5000000-0000-4000-8000-000000000526", "Unauthorized Caller", "nobody@geoassets.test",
        organizationId: null, tenantDomain: null, [], OidcAudiences.Kernel);

    /// <summary>A vertical host's service principal (client credentials) for the kernel: the ServiceCaller app role, no user.</summary>
    public static readonly OidcPersona ServiceCaller = new(
        "service-caller",
        "a6000000-0000-4000-8000-000000000526",
        "a6000000-0000-4000-8000-000000000526",
        "GeoAssets Service Caller",
        string.Empty,
        OrganizationId: null,
        TenantDomain: null,
        [ServiceCallerRole],
        [],
        OidcAudiences.Kernel,
        IsApplication: true);

    /// <summary>Every persona, by <see cref="OidcPersona.Name"/>.</summary>
    public static IReadOnlyList<OidcPersona> All { get; } =
        [KernelAdmin, CemarOperator, CoelbaOperator, NeutralOperatorReviewer, FieldServiceContractor, UnauthorizedCaller, ServiceCaller];

    private static OidcPersona User(
        string name, string objectId, string displayName, string email, Guid? organizationId, string? tenantDomain,
        IReadOnlyList<string> roles, string audience) =>
        new(name, objectId, objectId, displayName, email, organizationId, tenantDomain, roles, [AccessScope], audience);
}
