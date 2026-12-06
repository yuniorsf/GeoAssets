using System.Diagnostics;
using System.Net;
using FluentAssertions;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using GeoAssets.Testing.Postgres;
using Npgsql;
using Xunit;

namespace GeoAssets.NeutralOperator.Server.Tests.Http;

/// <summary>
/// XD01-603 (found by the XD01-558 pilot rehearsal): on the NeutralOperator host, the chassis' <c>GET service-orders</c> lists an
/// order of another organization that the caller's organization reaches through a grant on service orders — the distributor
/// seeing the ISP's attachment requests — exactly as the by-id read returns it, and stops listing it once the grant is gone.
/// An organization holding no grant never sees it. The grants are the kernel's answer for the caller
/// (<c>/api/identity/me/cross-org-entitlements</c>), read on every request. Under row-level security — the host connected as a
/// role that neither owns the tables nor bypasses it, as in production — the order is listed only once the kernel identity
/// sync has mirrored the grant into this host's database.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class GrantedOrderListTests
{
    private const string Order = "no-granted-list-1";
    private const string Grantee = "contractor";
    private const string Outsider = "outsider-admin";

    /// <summary>A production-like application role: every table's rows, but neither their owner nor exempt from row-level security.</summary>
    private const string AppRole = "neutral_operator_host_app_role_603";

    private const string AppRoleSql =
        $"""
        DO $$
        BEGIN
           IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{AppRole}') THEN
              CREATE ROLE {AppRole} LOGIN NOBYPASSRLS PASSWORD '{AppRole}';
           END IF;
        EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL;
        END $$;

        GRANT USAGE ON SCHEMA public, neutral_operator TO {AppRole};
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public, neutral_operator TO {AppRole};
        GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public, neutral_operator TO {AppRole};
        """;

    private static CrossOrgEntitlementsDto Granted(params string[] orderTypeIds) => new(
        [
            new CrossOrgGrantEntitlementDto(
                TestIdentities.OwnerOrganization, "Owner", "ServiceOrder", ScopeId: null, OrderTypeIds: orderTypeIds,
                AllowedActions: ["serviceorders:view", "serviceorders:approve", "serviceorders:reject", "serviceorders:annotate"],
                RequiredRole: null, RequiresScopedRole: false, ExpiresAt: null),
        ],
        []);

    private static async Task<NeutralOperatorHost> HostWithOrderAsync(Action<FakeKernel>? configureKernel = null)
    {
        var host = await NeutralOperatorHost.StartAsync(configureKernel);
        using var owner = host.ClientFor("owner-admin");
        (await owner.CreateOrderAsync(Order)).StatusCode.Should().Be(HttpStatusCode.Created);
        return host;
    }

    private static async Task<string[]> ListedAsync(HttpClient client) =>
        [.. (await (await client.GetAsync(NeutralOperatorApi.Route("service-orders"))).ReadJsonAsync())
            .EnumerateArray().Select(o => o.GetProperty("id").GetString()!)];

    [Fact]
    public async Task AGrantOnTheOwnersServiceOrders_ListsItsOrder_AsTheByIdReadReturnsIt()
    {
        await using var host = await HostWithOrderAsync(kernel => kernel.Entitlements[Grantee] = Granted());
        using var grantee = host.ClientFor(Grantee);

        (await ListedAsync(grantee)).Should().Equal(Order);
        (await (await grantee.GetOrderAsync(Order)).ReadJsonAsync()).GetProperty("organizationId").GetGuid()
            .Should().Be(TestIdentities.OwnerOrganization);
        using var owner = host.ClientFor("owner-admin");
        (await ListedAsync(owner)).Should().Equal(Order);
    }

    [Fact]
    public async Task OnceTheGrantIsRevoked_TheOrderIsNoLongerListed()
    {
        await using var host = await HostWithOrderAsync(kernel => kernel.Entitlements[Grantee] = Granted());
        using var grantee = host.ClientFor(Grantee);
        (await ListedAsync(grantee)).Should().Equal(Order);

        host.Kernel.Entitlements.TryRemove(Grantee, out _).Should().BeTrue();

        (await ListedAsync(grantee)).Should().BeEmpty();
        (await grantee.GetOrderAsync(Order)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AnOrganizationWithoutAGrant_NeverSeesTheOrder()
    {
        await using var host = await HostWithOrderAsync(kernel => kernel.Entitlements[Grantee] = Granted());
        using var outsider = host.ClientFor(Outsider);

        (await ListedAsync(outsider)).Should().BeEmpty();
        (await outsider.GetOrderAsync(Order)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AGrantLimitedToAnotherOrderType_DoesNotListTheOrder()
    {
        await using var host = await HostWithOrderAsync(kernel => kernel.Entitlements[Grantee] = Granted("isp-tenant-attachment-request"));
        using var grantee = host.ClientFor(Grantee);

        (await ListedAsync(grantee)).Should().BeEmpty();
        (await grantee.GetOrderAsync(Order)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task UnderRowLevelSecurity_TheGrantedOrderIsListed_OnceTheKernelIdentitySyncHasMirroredTheGrant()
    {
        await using var databases = new TrackedDatabases();
        var connectionString = await AsAppRoleAsync(await NeutralOperatorDatabase.CreateMigratedAsync(databases));
        await using var host = await NeutralOperatorHost.StartAsync(
            kernel => kernel.Entitlements[Grantee] = Granted(),
            settings: new Dictionary<string, string?>(StringComparer.Ordinal) { ["OrganizationGrantSync:PollInterval"] = "00:00:00.100" },
            connectionString: connectionString);
        using (var owner = host.ClientFor("owner-admin"))
            (await owner.CreateOrderAsync(Order)).StatusCode.Should().Be(HttpStatusCode.Created);
        using var grantee = host.ClientFor(Grantee);

        (await ListedAsync(grantee)).Should().BeEmpty("the database admits another organization's row only through a mirrored grant");

        host.Kernel.GrantSyncFeed.Enqueue(new OrganizationGrantSyncEntry
        {
            SequenceNumber = 1,
            GrantId = new Guid("67a70000-0000-4000-8000-000000000613"),
            GranteeOrganizationId = TestIdentities.OtherOrganization,
            ResourceOrganizationId = TestIdentities.OwnerOrganization,
            ResourceType = "ServiceOrder",
            IsActive = true,
            AllowedActions = ["serviceorders:view"],
        });

        var clock = Stopwatch.StartNew();
        while ((await ListedAsync(grantee)).Length == 0)
        {
            clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30), "the grant sync polls every 100 ms");
            await Task.Delay(50);
        }

        (await ListedAsync(grantee)).Should().Equal(Order);
        using var outsider = host.ClientFor(Outsider);
        (await ListedAsync(outsider)).Should().BeEmpty();
    }

    /// <summary>Grants <see cref="AppRole"/> the database's rows; returns <paramref name="connectionString"/> logging in as it.</summary>
    private static async Task<string> AsAppRoleAsync(string connectionString)
    {
        await using (var owner = await KernelTables.OpenAsOwnerAsync(connectionString))
        await using (var grant = owner.CreateCommand())
        {
            grant.CommandText = AppRoleSql;
            await grant.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(connectionString) { Username = AppRole, Password = AppRole }.ConnectionString;
    }
}
