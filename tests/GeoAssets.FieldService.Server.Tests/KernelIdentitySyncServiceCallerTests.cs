using System.Net;
using FluentAssertions;
using GeoAssets.Identity.Authorization;
using GeoAssets.Workflow.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>
/// XD01-560: the real FieldService host's identity sync clients — <see cref="IOrganizationGrantSyncClient"/> and
/// <see cref="IScopedRoleAssignmentSyncClient"/>, as the chassis' sync workers resolve them — call the kernel's
/// <c>/api/identity/…/sync</c> feeds as <c>GeoAssets.ServiceCaller</c> (ServiceAuth's bearer token), and a kernel that keeps
/// refusing them is visible: <c>/readyz</c> 503 (<c>/healthz</c> still 200), a warning, and the
/// <c>geoassets.fieldservice.kernel_identity_sync</c> counter. The kernel is a WireMock.Net stub in this process that answers
/// only the service caller's token; the workers are off and no database is opened, so the clients are driven directly.
/// </summary>
public sealed class KernelIdentitySyncServiceCallerTests : IDisposable
{
    private const string NoDatabase = "Host=localhost;Port=1;Database=fieldservice_sync_test;Username=boot;Password=boot;Timeout=1";
    private const string Grants = KernelIdentitySyncOutcomeHandler.OrganizationGrantsFeed;
    private const string ScopedRoles = KernelIdentitySyncOutcomeHandler.ScopedRoleAssignmentsFeed;

    private readonly KernelIdentitySyncStub _kernel = new();
    private readonly CapturedLogs _logs = new();
    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var disposable in Enumerable.Reverse(_disposables)) disposable.Dispose();
        _kernel.Dispose();
        _logs.Dispose();
    }

    private (WebApplicationFactory<GeoCoreAssetQueryAdapter> Host, KernelIdentitySyncMeasurements Metrics) Boot(MutableServiceCallerToken? token)
    {
        var host = KernelIdentitySyncTestHost.Create(NoDatabase, _kernel, token, _logs, runSyncWorkers: false);
        _disposables.Add(host);
        var metrics = new KernelIdentitySyncMeasurements(host.Services);
        _disposables.Add(metrics);
        return (host, metrics);
    }

    private static async Task<HttpStatusCode> ReadinessAsync(WebApplicationFactory<GeoCoreAssetQueryAdapter> host, string route = "/readyz")
    {
        using var http = host.CreateClient();
        using var response = await http.GetAsync(new Uri(route, UriKind.Relative));
        return response.StatusCode;
    }

    private static async Task PollBothAsync(IServiceProvider services, int times)
    {
        var grants = services.GetRequiredService<IOrganizationGrantSyncClient>();
        var scopedRoles = services.GetRequiredService<IScopedRoleAssignmentSyncClient>();
        for (var i = 0; i < times; i++)
        {
            await FluentActions.Awaiting(() => grants.GetSyncBatchAsync(0, 500)).Should().ThrowAsync<HttpRequestException>();
            await FluentActions.Awaiting(() => scopedRoles.GetSyncBatchAsync(0, 500)).Should().ThrowAsync<HttpRequestException>();
        }
    }

    [Fact]
    public async Task BothSyncClients_SendTheServiceCallerBearer_AndReadTheKernelsFeeds()
    {
        var token = new MutableServiceCallerToken(KernelIdentitySyncStub.ServiceCallerToken);
        var (host, metrics) = Boot(token);

        var grants = await host.Services.GetRequiredService<IOrganizationGrantSyncClient>().GetSyncBatchAsync(0, 500);
        var scopedRoles = await host.Services.GetRequiredService<IScopedRoleAssignmentSyncClient>().GetSyncBatchAsync(0, 500);

        grants.Should().ContainSingle().Which.GrantId.Should().Be(KernelIdentitySyncStub.Grant.GrantId);
        scopedRoles.Should().ContainSingle().Which.ExternalObjectId.Should().Be(KernelIdentitySyncStub.ScopedRole.ExternalObjectId);
        _kernel.AuthorizationsTo(KernelIdentitySyncStub.GrantsPath).Should().Equal("Bearer " + KernelIdentitySyncStub.ServiceCallerToken);
        _kernel.AuthorizationsTo(KernelIdentitySyncStub.ScopedRolesPath).Should().Equal("Bearer " + KernelIdentitySyncStub.ServiceCallerToken);
        token.Requests.Should().Be(2, "every request asks the provider, which caches the token itself");
        metrics.Count(Grants, "synced").Should().Be(1);
        metrics.Count(ScopedRoles, "synced").Should().Be(1);
        (await ReadinessAsync(host)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task WithoutServiceAuth_TheRequestsCarryNoToken_AndTheKernelRefusesThem()
    {
        var (host, metrics) = Boot(token: null);
        var grants = host.Services.GetRequiredService<IOrganizationGrantSyncClient>();

        var refusal = await FluentActions.Awaiting(() => grants.GetSyncBatchAsync(0, 500)).Should().ThrowAsync<HttpRequestException>();

        refusal.Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _kernel.AuthorizationsTo(KernelIdentitySyncStub.GrantsPath).Should().Equal([null]);
        metrics.Count(Grants, "unauthorized").Should().Be(1);
    }

    [Fact]
    public async Task APersistentRefusal_MakesTheHostUnready_WarnsOnce_AndCounts_UntilTheKernelAcceptsAgain()
    {
        var token = new MutableServiceCallerToken("a-token-the-kernel-does-not-accept");
        var (host, metrics) = Boot(token);

        await PollBothAsync(host.Services, KernelIdentitySyncState.PersistentAuthFailureThreshold - 1);
        (await ReadinessAsync(host)).Should().Be(HttpStatusCode.OK, "two refusals may still be a kernel restart");

        await PollBothAsync(host.Services, 2);

        (await ReadinessAsync(host)).Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ReadinessAsync(host, "/healthz")).Should().Be(HttpStatusCode.OK, "liveness: a restart fixes no credential");
        metrics.Count(Grants, "unauthorized").Should().Be(4);
        metrics.Count(ScopedRoles, "unauthorized").Should().Be(4);
        var warnings = _logs.Entries.Where(e => e.EventId == 5601).ToList();
        warnings.Should().HaveCount(2, "one warning per feed when it becomes persistent, not one per poll");
        warnings.Should().OnlyContain(e => e.Level == LogLevel.Warning && e.Message.Contains("401 Unauthorized", StringComparison.Ordinal)
            && e.Message.Contains("GeoAssets.ServiceCaller", StringComparison.Ordinal));

        token.Token = KernelIdentitySyncStub.ServiceCallerToken;
        await host.Services.GetRequiredService<IOrganizationGrantSyncClient>().GetSyncBatchAsync(0, 500);
        (await ReadinessAsync(host)).Should().Be(HttpStatusCode.ServiceUnavailable, "the scoped-role feed is still refused");
        await host.Services.GetRequiredService<IScopedRoleAssignmentSyncClient>().GetSyncBatchAsync(0, 500);

        (await ReadinessAsync(host)).Should().Be(HttpStatusCode.OK);
        _logs.Entries.Where(e => e.EventId == 5602).Should().HaveCount(2);
    }

    [Fact]
    public async Task AForbiddenServiceCaller_IsAnAuthenticationFailure()
    {
        var (host, metrics) = Boot(new MutableServiceCallerToken(KernelIdentitySyncStub.ServiceCallerToken));
        _kernel.FailEverything(403);

        await PollBothAsync(host.Services, KernelIdentitySyncState.PersistentAuthFailureThreshold);

        (await ReadinessAsync(host)).Should().Be(HttpStatusCode.ServiceUnavailable);
        metrics.Count(Grants, "forbidden").Should().Be(3);
    }

    [Fact]
    public async Task AnUnobtainableToken_IsAnAuthenticationFailure_AndNothingReachesTheKernel()
    {
        var token = new MutableServiceCallerToken(KernelIdentitySyncStub.ServiceCallerToken)
        {
            Failure = new InvalidOperationException("AADSTS7000215: Invalid client secret provided."),
        };
        var (host, metrics) = Boot(token);

        await PollBothAsync(host.Services, KernelIdentitySyncState.PersistentAuthFailureThreshold);

        _kernel.Server.LogEntries.Should().BeEmpty();
        metrics.Count(Grants, "token-unavailable").Should().Be(3);
        (await ReadinessAsync(host)).Should().Be(HttpStatusCode.ServiceUnavailable);
        _logs.Entries.Should().Contain(e => e.EventId == 5601 && e.Message.Contains("AADSTS7000215", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AKernelOutage_IsCountedAsFailed_ButLeavesTheHostReady()
    {
        var (host, metrics) = Boot(new MutableServiceCallerToken(KernelIdentitySyncStub.ServiceCallerToken));
        _kernel.FailEverything(503);

        await PollBothAsync(host.Services, KernelIdentitySyncState.PersistentAuthFailureThreshold + 1);

        metrics.Count(Grants, "failed").Should().Be(4);
        (await ReadinessAsync(host)).Should().Be(HttpStatusCode.OK, "an outage heals by itself; only a credential problem is not ready");
        _logs.Entries.Should().NotContain(e => e.EventId == 5601);
    }

    [Theory]
    [InlineData("http://kernel:8080/api/identity/organization-grants/sync?after=0&take=500", "organization-grants")]
    [InlineData("http://kernel:8080/api/identity/scoped-role-assignments/sync?after=7&take=1", "scoped-role-assignments")]
    [InlineData("http://kernel:8080/api/identity/users/sync", "other")]
    [InlineData("http://kernel:8080/api/identity/organization-grants", "other")]
    [InlineData(null, "other")]
    public void FeedOf_NamesOnlyTheTwoKnownFeeds(string? url, string expected) =>
        KernelIdentitySyncOutcomeHandler.FeedOf(url is null ? null : new Uri(url)).Should().Be(expected);
}
