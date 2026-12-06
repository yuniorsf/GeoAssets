using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Server.Tests.MembershipOrganization;
using GeoAssets.Server.Tests.Routing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GeoAssets.Server.Tests.SiloWrites;

/// <summary>
/// The real kernel host (postgres-spatial) on the shared Testcontainers database configured as a distributor silo
/// (XD01-493): <see cref="SiloTenancy.Key"/> = <see cref="SiloOrganizationId"/> and
/// <c>GeoAssets:Tenancy:OrganizationFromMembership</c> on, signed in by <see cref="MembershipAuthenticationHandler"/>,
/// with the callers' authorization state from <see cref="SiloAuthorizationService"/> and the grants from
/// <see cref="SiloGrantRepository"/>. Its tests share <see cref="MembershipOrganizationHost"/>'s collection, so the two
/// hosts — which seed the same database when they start — never start at once.
/// </summary>
internal static class SiloWritesHost
{
    public const string CollectionName = MembershipOrganizationHost.CollectionName;

    public static readonly Guid SiloOrganizationId = Guid.Parse("5110f00d-0000-4000-8000-000000000493");

    private static readonly SemaphoreSlim StartLock = new(1, 1);
    private static MembershipOrganizationHostContext? _context;
    private static WebApplicationFactory<HttpTenantContext>? _factory;

    public static async Task<MembershipOrganizationHostContext> GetAsync()
    {
        await StartLock.WaitAsync();
        try
        {
            if (_context is { } existing)
            {
                return existing;
            }

            _ = await ServerHostFixture.GetServicesAsync();
            var baseFactory = await ServerHostFixture.CreateUnstartedFactoryAsync("postgres-spatial");
            _factory = baseFactory.WithWebHostBuilder(ConfigureSilo);

            var connectionString = _factory.Services.GetRequiredService<IConfiguration>()["ConnectionStrings:GeoAssets"]!;
            _context = new MembershipOrganizationHostContext(_factory.CreateClient(), connectionString);
            return _context;
        }
        finally
        {
            StartLock.Release();
        }
    }

    /// <summary>
    /// Configures a kernel host as this silo: <see cref="SiloTenancy.Key"/>, the membership organization, the test callers'
    /// authorization state and grants, and their sign-in.
    /// </summary>
    public static void ConfigureSilo(IWebHostBuilder host)
    {
        ArgumentNullException.ThrowIfNull(host);
        host.UseSetting(SiloTenancy.Key, SiloOrganizationId.ToString("D"));
        host.UseSetting(CallerMembershipOrganizationExtensions.EnabledKey, "true");
        host.ConfigureTestServices(services =>
        {
            services.AddScoped<IGeoAuthorizationService, SiloAuthorizationService>();
            services.AddScoped<IOrganizationGrantRepository, SiloGrantRepository>();
            services.AddScoped<ICurrentUserAccessor>(sp => new ClaimsPrincipalCurrentUserAccessor(
                () => sp.GetRequiredService<IHttpContextAccessor>().HttpContext?.User,
                new ClaimMapping
                {
                    ObjectIdClaimTypes = ClaimMapping.EntraDefault.ObjectIdClaimTypes,
                    EmailClaimTypes = ClaimMapping.EntraDefault.EmailClaimTypes,
                    DisplayNameClaimTypes = ClaimMapping.EntraDefault.DisplayNameClaimTypes,
                    RoleClaimTypes = ClaimMapping.EntraDefault.RoleClaimTypes,
                    OrganizationIdClaimTypes = [MembershipAuthenticationHandler.OrganizationClaim],
                }));
            services.AddAuthentication(options =>
                {
                    options.DefaultScheme = MembershipAuthenticationHandler.SchemeName;
                    options.DefaultAuthenticateScheme = MembershipAuthenticationHandler.SchemeName;
                    options.DefaultChallengeScheme = MembershipAuthenticationHandler.SchemeName;
                    options.DefaultForbidScheme = MembershipAuthenticationHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, MembershipAuthenticationHandler>(MembershipAuthenticationHandler.SchemeName, _ => { });
        });
    }

    /// <summary>Whether the started host registered the silo tenancy (the wiring of <c>Program.cs</c>).</summary>
    public static SiloTenancy? RegisteredTenancy() => _factory?.Services.GetService<SiloTenancy>();
}
