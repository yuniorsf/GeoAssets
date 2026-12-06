using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using GeoAssets.Identity.Authorization;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Persistence;
using GeoAssets.Workflow.Persistence.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace GeoAssets.Server.Tests.IpBillingBridge;

/// <summary>
/// XD01-603 on the IpBilling host: the chassis' kernel identity sync — the organization-grant and scoped-role mirror workers,
/// their clients reading the kernel's <c>/api/identity/…/sync</c> feeds as <c>GeoAssets.ServiceCaller</c> under the kernel root
/// of <c>GeoCoreServer:BaseUrl</c>, and their readiness check on the chassis' <c>/readyz</c> — and the grant-aware read path
/// the chassis' order list includes the orders the caller's grants reach through. The feeds are the kernel's own routes
/// (<see cref="StubKernel"/>); the host's database is never connected to, so the workers' polls never reach the kernel and
/// the clients are driven directly.
/// </summary>
public sealed class IpBillingKernelIdentitySyncTests
{
    private const string GrantsFeed = "/api/identity/organization-grants/sync";

    private static readonly Guid Distribuidora = new("d0d0d0d0-0000-4000-8000-000000000603");
    private static readonly Guid Prefeitura = new("a0a0a0a0-0000-4000-8000-000000000603");

    private static async Task<HttpStatusCode> StatusAsync(IpBillingBridgeHost host, string route)
    {
        using var client = host.ClientFor(null);
        using var response = await client.GetAsync(new Uri(route, UriKind.Relative));
        return response.StatusCode;
    }

    [Fact]
    public async Task TheHost_ComposesTheSyncWorkers_TheirClients_TheReadinessCheck_AndTheGrantAwareReader()
    {
        await using var host = await IpBillingBridgeHost.StartAsync();

        var hosted = host.Services.GetServices<IHostedService>().ToList();
        hosted.OfType<OrganizationGrantSyncWorker>().Should().ContainSingle();
        hosted.OfType<ScopedRoleAssignmentSyncWorker>().Should().ContainSingle();
        host.Services.GetRequiredService<IOrganizationGrantSyncClient>().Should().BeOfType<HttpOrganizationGrantSyncClient>();
        host.Services.GetRequiredService<IScopedRoleAssignmentSyncClient>().Should().BeOfType<HttpScopedRoleAssignmentSyncClient>();
        host.Services.GetRequiredService<KernelIdentitySyncEndpoint>().DefaultIdentityBaseUrl
            .Should().Be(new Uri($"{IpBillingBridgeHost.KernelBaseUrl}/api/identity"));

        var check = host.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Should().ContainSingle(r => r.Name == KernelIdentitySyncHealthCheck.Name).Subject;
        check.Tags.Should().Contain(VerticalRegistrationHealthCheck.ReadinessTag, "the chassis' /readyz reports it");

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetService<ICrossOrganizationServiceOrderReader>().Should().BeOfType<EFServiceOrderRepository>();
    }

    [Fact]
    public async Task TheGrantFeed_IsReadFromTheKernelsIdentityApi_AsTheServiceCaller()
    {
        await using var host = await IpBillingBridgeHost.StartAsync();
        using (var client = host.ClientFor(BridgeCallers.ServiceCallerToken))
        {
            using var created = await client.PostAsJsonAsync(
                new Uri("/api/ip-billing/municipio-grants/sync", UriKind.Relative),
                new { ibgeCode = "2927408", distribuidoraOrganizationId = Distribuidora, prefeituraOrganizationId = Prefeitura, grantedBy = "test" });
            created.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        var grant = (await host.Kernel.ActiveGrantsAsync(Prefeitura, Distribuidora)).Should().ContainSingle().Subject;

        var batch = await host.Services.GetRequiredService<IOrganizationGrantSyncClient>().GetSyncBatchAsync(0, 500);

        batch.Should().Contain(e => e.GrantId == grant.Id && e.GranteeOrganizationId == Prefeitura && e.ResourceOrganizationId == Distribuidora);
        host.Kernel.To(HttpMethod.Get, GrantsFeed).Should().ContainSingle()
            .Which.Authorization.Should().Be($"Bearer {BridgeCallers.ServiceCallerToken}");
    }

    [Fact]
    public async Task AKernelThatKeepsRefusingTheFeeds_MakesTheHostUnready_UntilItAcceptsThemAgain()
    {
        await using var host = await IpBillingBridgeHost.StartAsync();
        await IpBillingBridgeHost.UntilAsync(async () => await StatusAsync(host, "/readyz") == HttpStatusCode.OK);
        var grants = host.Services.GetRequiredService<IOrganizationGrantSyncClient>();

        host.ServiceTokens.Token = "a-token-the-kernel-does-not-accept";
        for (var i = 0; i < KernelIdentitySyncState.PersistentAuthFailureThreshold; i++)
            await FluentActions.Awaiting(() => grants.GetSyncBatchAsync(0, 500)).Should().ThrowAsync<HttpRequestException>();

        (await StatusAsync(host, "/readyz")).Should().Be(HttpStatusCode.ServiceUnavailable);
        (await StatusAsync(host, "/healthz")).Should().Be(HttpStatusCode.OK, "liveness: a restart fixes no credential");

        host.ServiceTokens.Token = BridgeCallers.ServiceCallerToken;
        await grants.GetSyncBatchAsync(0, 500);
        (await StatusAsync(host, "/readyz")).Should().Be(HttpStatusCode.OK);
    }
}
