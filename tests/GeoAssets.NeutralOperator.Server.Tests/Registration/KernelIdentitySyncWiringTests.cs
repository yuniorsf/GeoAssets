using System.Diagnostics;
using System.Net;
using FluentAssertions;
using GeoAssets.Identity.Authorization;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Persistence;
using GeoAssets.Workflow.Persistence.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace GeoAssets.NeutralOperator.Server.Tests.Registration;

/// <summary>
/// XD01-603 on the NeutralOperator host: the chassis' kernel identity sync fills this host's organization-grant and scoped-role
/// mirrors — the rows its row-level security admits other organizations' orders by — from the kernel's
/// <c>/api/identity/…/sync</c> feeds as <c>GeoAssets.ServiceCaller</c>, under the kernel root it already knows
/// (<c>GeoCoreServer:BaseUrl</c>); a kernel that keeps refusing the feeds makes <c>/readyz</c> 503; and the grant-aware read
/// path is registered, so the chassis' order list includes the orders the caller's grants reach.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class KernelIdentitySyncWiringTests
{
    // SqlQueryRaw<string> maps a scalar result set through a column named "Value".
    private const string MirroredGrantsSql = """SELECT "GrantId"::text AS "Value" FROM "OrganizationGrantMirror" """;
    private const string MirroredScopedRolesSql = """SELECT "ExternalObjectId" AS "Value" FROM "ScopedRoleAssignmentMirror" """;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly Dictionary<string, string?> FastPolls = new(StringComparer.Ordinal)
    {
        ["OrganizationGrantSync:PollInterval"] = "00:00:00.100",
    };

    private static readonly OrganizationGrantSyncEntry Grant = new()
    {
        SequenceNumber = 1,
        GrantId = new Guid("67a70000-0000-4000-8000-000000000603"),
        GranteeOrganizationId = TestIdentities.OtherOrganization,
        ResourceOrganizationId = TestIdentities.OwnerOrganization,
        ResourceType = "ServiceOrder",
        IsActive = true,
        AllowedActions = ["serviceorders:view"],
    };

    private static readonly ScopedRoleAssignmentSyncEntry ScopedRole = new()
    {
        SequenceNumber = 1,
        UserId = new Guid("00000000-0000-4000-8000-000000000b02"),
        ExternalObjectId = "oid-contractor-603",
        ResourceOrganizationId = TestIdentities.OwnerOrganization,
        RoleNames = ["Contractor C1"],
        PermissionCodes = ["serviceorders:view"],
        IsActive = true,
    };

    [Fact]
    public async Task TheHost_ComposesTheSyncWorkers_TheirClients_TheReadinessCheck_AndTheGrantAwareReader()
    {
        await using var host = await NeutralOperatorHost.StartAsync();

        var hosted = host.Services.GetServices<IHostedService>().ToList();
        hosted.OfType<OrganizationGrantSyncWorker>().Should().ContainSingle();
        hosted.OfType<ScopedRoleAssignmentSyncWorker>().Should().ContainSingle();
        host.Services.GetRequiredService<IOrganizationGrantSyncClient>().Should().BeOfType<HttpOrganizationGrantSyncClient>();
        host.Services.GetRequiredService<IScopedRoleAssignmentSyncClient>().Should().BeOfType<HttpScopedRoleAssignmentSyncClient>();
        host.Services.GetRequiredService<KernelIdentitySyncEndpoint>().DefaultIdentityBaseUrl
            .Should().Be(new Uri($"{NeutralOperatorHost.KernelBaseUrl}/api/identity"));

        var check = host.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Should().ContainSingle(r => r.Name == KernelIdentitySyncHealthCheck.Name).Subject;
        check.Tags.Should().Contain(VerticalRegistrationHealthCheck.ReadinessTag, "the chassis' /readyz reports it");

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetService<ICrossOrganizationServiceOrderReader>().Should().BeOfType<EFServiceOrderRepository>();
    }

    [Fact]
    public async Task TheSyncLoops_MirrorTheKernelsFeeds_AsTheServiceCaller_UnderTheKernelRoot()
    {
        await using var host = await NeutralOperatorHost.StartAsync(
            kernel =>
            {
                kernel.GrantSyncFeed.Enqueue(Grant);
                kernel.ScopedRoleSyncFeed.Enqueue(ScopedRole);
            },
            settings: FastPolls);

        await EventuallyAsync(async () =>
            (await DatabaseProbe.ValuesAsync(host.ConnectionString, MirroredGrantsSql)).Count == 1
            && (await DatabaseProbe.ValuesAsync(host.ConnectionString, MirroredScopedRolesSql)).Count == 1);

        (await DatabaseProbe.ValueAsync(host.ConnectionString, MirroredGrantsSql)).Should().Be(Grant.GrantId.ToString());
        (await DatabaseProbe.ValueAsync(host.ConnectionString, MirroredScopedRolesSql)).Should().Be(ScopedRole.ExternalObjectId);
        var feeds = host.Kernel.Requests.Where(r => r.Path.EndsWith("/sync", StringComparison.Ordinal)).ToList();
        feeds.Select(r => r.Path).Should().Contain(["/api/identity/organization-grants/sync", "/api/identity/scoped-role-assignments/sync"]);
        feeds.Should().OnlyContain(r => r.Host == new Uri(NeutralOperatorHost.KernelBaseUrl).Host
            && r.Authorization == $"Bearer {FakeServiceAuthTokenProvider.Token}");
    }

    [Fact]
    public async Task AKernelThatKeepsRefusingTheFeeds_MakesTheHostUnready_ButLeavesItLive()
    {
        await using var host = await NeutralOperatorHost.StartAsync(kernel => kernel.IdentitySyncRefused = true, settings: FastPolls);
        using var anonymous = host.ClientFor(null);

        var state = host.Services.GetRequiredService<KernelIdentitySyncState>();
        await EventuallyAsync(async () => state.Feeds.Count == 2 && state.Feeds.All(f => f.IsPersistentlyRejected)
            && await StatusAsync(anonymous, "/readyz") == HttpStatusCode.ServiceUnavailable);

        (await StatusAsync(anonymous, "/healthz")).Should().Be(HttpStatusCode.OK);
        state.Feeds.Select(f => f.LastOutcome).Should().AllBeEquivalentTo(KernelIdentitySyncOutcome.Unauthorized);

        host.Kernel.IdentitySyncRefused = false;
        await EventuallyAsync(async () => await StatusAsync(anonymous, "/readyz") == HttpStatusCode.OK);
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, string route)
    {
        using var response = await client.GetAsync(new Uri(route, UriKind.Relative));
        return response.StatusCode;
    }

    private static async Task EventuallyAsync(Func<Task<bool>> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!await condition())
        {
            clock.Elapsed.Should().BeLessThan(Patience, "the sync loops poll every 100 ms");
            await Task.Delay(50);
        }
    }
}
