using System.Net;
using System.Net.Http.Headers;
using System.Text;
using FluentAssertions;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Server.Tests.FeatureImport;
using GeoAssets.Server.Tests.Routing;
using GeoAssets.Testing.Oidc;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Server.Tests.Oidc;

/// <summary>
/// XD01-526: a token's caller reaching the kernel's tenant-scoped PostGIS reads end to end. The real kernel <c>Program</c>
/// (postgres-spatial, on its database of the shared PostGIS server, <c>GeoAssets:Tenancy:OrganizationFromMembership</c> on as
/// on a distributor silo) validates RS256 tokens of a local OpenID Connect provider (<see cref="OidcTestServer"/>) with its own
/// Microsoft.Identity.Web bearer validation — pointed at it through <c>AzureAdCiam</c> settings only, with no authentication
/// handler, authorization service or current-user accessor replaced. The token's <c>oid</c> names the caller's identity record,
/// whose organization scopes the catalog (and the row-level security) a read runs under; its <c>roles</c> resolve to the seeded
/// role permissions. A CEMAR operator reads CEMAR's feature, a COELBA operator does not see it, and a forged or expired token
/// claiming the CEMAR operator never reads anything.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Gateway")]
public sealed class KernelOidcTenantScopeTests
{
    private const double Lon = -44.302;
    private const double Lat = -2.530;

    [Fact]
    public async Task EachDistributorsOperator_ReadsOnlyItsOwnOrganizationsFeatures()
    {
        var kernel = await TenantScopeKernel.GetAsync();
        var (cemar, cemarFeature) = await kernel.SeedOrganizationAsync("CEMAR");
        var (coelba, coelbaFeature) = await kernel.SeedOrganizationAsync("COELBA");
        var (_, cemarOperator) = await kernel.MemberAsync(OidcPersonas.CemarOperator, cemar);
        var (_, coelbaOperator) = await kernel.MemberAsync(OidcPersonas.CoelbaOperator, coelba);

        (await kernel.ReadFeatureAsync(cemarOperator, cemarFeature)).Should().Be(HttpStatusCode.OK);
        (await kernel.ReadFeatureAsync(coelbaOperator, coelbaFeature)).Should().Be(HttpStatusCode.OK);
        (await kernel.ReadFeatureAsync(coelbaOperator, cemarFeature)).Should().Be(HttpStatusCode.NotFound, "CEMAR's feature is outside COELBA's scope");
        (await kernel.ReadFeatureAsync(cemarOperator, coelbaFeature)).Should().Be(HttpStatusCode.NotFound, "COELBA's feature is outside CEMAR's scope");
    }

    [Fact]
    public async Task ACallerWithoutAMembership_SeesNoOrganizationsFeature()
    {
        var kernel = await TenantScopeKernel.GetAsync();
        var (_, cemarFeature) = await kernel.SeedOrganizationAsync("CEMAR");
        var outsider = kernel.Idp.Token(OidcPersonas.KernelAdmin.WithFreshIdentity()).Build();

        (await kernel.ReadFeatureAsync(outsider, cemarFeature)).Should().Be(HttpStatusCode.NotFound, "an organization-less caller reads the shared catalog only");
    }

    [Fact]
    public async Task AnAuthenticatedCallerWithoutARole_IsForbidden()
    {
        var kernel = await TenantScopeKernel.GetAsync();
        var (cemar, cemarFeature) = await kernel.SeedOrganizationAsync("CEMAR");
        var (_, roleless) = await kernel.MemberAsync(OidcPersonas.UnauthorizedCaller, cemar);

        (await kernel.ReadFeatureAsync(roleless, cemarFeature)).Should().Be(HttpStatusCode.Forbidden);
    }

    public static TheoryData<string> Forgeries => new() { "foreign-key", "foreign-key-claiming-the-active-kid", "expired", "wrong-audience", "alg-none" };

    [Theory]
    [MemberData(nameof(Forgeries))]
    public async Task ANegativeTokenClaimingAMember_IsRefused_BeforeAnyRead(string forgery)
    {
        var kernel = await TenantScopeKernel.GetAsync();
        var (cemar, cemarFeature) = await kernel.SeedOrganizationAsync("CEMAR");
        var (member, genuine) = await kernel.MemberAsync(OidcPersonas.CemarOperator, cemar);
        (await kernel.ReadFeatureAsync(genuine, cemarFeature)).Should().Be(HttpStatusCode.OK, "the member's genuine token reads the feature");
        var token = kernel.Idp.Token(member);
        var forged = forgery switch
        {
            "foreign-key" => token.SignedByForeignKey(),
            "foreign-key-claiming-the-active-kid" => token.SignedByForeignKey(claimActiveKeyId: true),
            "expired" => token.Expired(),
            "wrong-audience" => token.WithAudience(OidcAudiences.FieldService),
            "alg-none" => token.WithoutSignature(),
            _ => throw new ArgumentOutOfRangeException(nameof(forgery), forgery, null),
        };

        (await kernel.ReadFeatureAsync(forged.Build(), cemarFeature)).Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>The kernel host of these tests (one per test process), its identity provider and database.</summary>
    private sealed class TenantScopeKernel
    {
        private static readonly SemaphoreSlim StartLock = new(1, 1);
        private static TenantScopeKernel? _instance;

        private readonly HttpClient _client;
        private readonly string _connectionString;

        private TenantScopeKernel(OidcTestServer idp, HttpClient client, string connectionString)
        {
            Idp = idp;
            _client = client;
            _connectionString = connectionString;
        }

        public OidcTestServer Idp { get; }

        public static async Task<TenantScopeKernel> GetAsync()
        {
            await StartLock.WaitAsync();
            try
            {
                if (_instance is not null) return _instance;

                _ = await ServerHostFixture.GetServicesAsync(); // the shared database is migrated and seeded first
                var idp = OidcTestServer.Start();
                var baseFactory = await ServerHostFixture.CreateUnstartedFactoryAsync("postgres-spatial");
                WebApplicationFactory<HttpTenantContext> factory = baseFactory.WithWebHostBuilder(host =>
                {
                    host.UseSetting(CallerMembershipOrganizationExtensions.EnabledKey, "true");
                    foreach (var (key, value) in idp.CiamSettings(OidcAudiences.Kernel)) host.UseSetting(key, value);
                });

                var connectionString = factory.Services.GetRequiredService<IConfiguration>()["ConnectionStrings:GeoAssets"]!;
                _instance = new TenantScopeKernel(idp, factory.CreateClient(), connectionString);
                return _instance;
            }
            finally
            {
                StartLock.Release();
            }
        }

        /// <summary>A new organization with one feature of its own, imported by the ServiceCaller persona's token.</summary>
        public async Task<(Guid Organization, string FeatureId)> SeedOrganizationAsync(string name)
        {
            var organization = Guid.NewGuid();
            await using (var identity = IdentityContext())
            {
                identity.Organizations.Add(new Organization
                {
                    Id = organization,
                    Name = $"{name} {organization:N}",
                    Slug = $"oidc-{organization:N}",
                    CreatedAt = TimeProvider.System.GetUtcNow().UtcDateTime,
                });
                await identity.SaveChangesAsync();
            }

            var type = await FeatureImportDatabase.SeedAssetTypeAsync(_connectionString, organization, GeometryType.Point);
            var featureId = FeatureImportRequests.NewId();
            using var request = new HttpRequestMessage(HttpMethod.Post,
                new Uri(FeatureImportRequests.ChunkUrl(organization, "oidc-" + organization.ToString("N"), "oidc/POSTE"), UriKind.Relative))
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(FeatureImportRequests.Ndjson(
                    [FeatureImportRequests.Feature(featureId, type, new GeoPoint(Lon, Lat))]))),
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-ndjson");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Idp.Token(OidcPersonas.ServiceCaller).Build());
            using var response = await _client.SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

            return (organization, featureId);
        }

        /// <summary>
        /// A fresh caller of <paramref name="persona"/>'s kind (new <c>oid</c>), member of <paramref name="organization"/>
        /// through its identity record, and a valid token for that caller.
        /// </summary>
        public async Task<(OidcPersona Member, string Token)> MemberAsync(OidcPersona persona, Guid organization)
        {
            var member = persona.WithFreshIdentity() with { OrganizationId = organization };
            await using (var identity = IdentityContext())
            {
                identity.Users.Add(new AppUser
                {
                    ExternalObjectId = member.ObjectId,
                    Email = member.Email,
                    DisplayName = member.DisplayName,
                    OrganizationId = organization,
                    CreatedAt = TimeProvider.System.GetUtcNow().UtcDateTime,
                });
                await identity.SaveChangesAsync();
            }

            return (member, Idp.Token(member).Build());
        }

        public async Task<HttpStatusCode> ReadFeatureAsync(string token, string featureId)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"/api/geoassets/features/{featureId}", UriKind.Relative));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await _client.SendAsync(request);
            return response.StatusCode;
        }

        private GeoIdentityDbContext IdentityContext() =>
            new(new DbContextOptionsBuilder<GeoIdentityDbContext>()
                .UseNpgsql(_connectionString, npgsql => npgsql.MigrationsAssembly("GeoAssets.Server"))
                .Options);
    }
}
