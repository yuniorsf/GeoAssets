using System.Net.Http.Json;
using System.Security.Claims;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Workflow.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace GeoAssets.Server.Tests.WorkflowHosting;

/// <summary>
/// XD01-561: a vertical host's tenant — what its interceptors stamp each connection and transaction with for row-level
/// security — is the caller's organization as the kernel answers it (<see cref="KernelCallerOrganization"/>, resolved once per
/// authenticated request by <see cref="KernelTenantContextExtensions.UseKernelCallerOrganization"/>), else the organization the
/// host's code entered for the unit of work, else <see cref="Guid.Empty"/>; never a token claim CIAM does not issue.
/// </summary>
public sealed class KernelTenantContextTests
{
    private static readonly Guid Own = new("a0a0a0a0-0000-4000-8000-000000000561");
    private static readonly Guid Other = new("b0b0b0b0-0000-4000-8000-000000000561");
    private static readonly Guid Scoped = new("c0c0c0c0-0000-4000-8000-000000000561");

    private const string PrincipalHeader = "X-Test-Principal";

    private sealed record Observed(bool IsResolved, Guid? OrganizationId, Guid TenantOrganizationId, bool ForwardedRequestAborted);

    private sealed class StubGeoAuthorizationService(Guid? organizationId, Exception? failure = null) : IGeoAuthorizationService
    {
        public int Calls { get; private set; }

        public CancellationToken LastToken { get; private set; }

        public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default)
        {
            Calls++;
            LastToken = ct;
            if (failure is not null) return Task.FromException<AuthorizationContext>(failure);

            return Task.FromResult(new AuthorizationContext
            {
                User = new AppUser
                {
                    Email = "caller@example.com",
                    DisplayName = "Caller",
                    CreatedAt = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc),
                    OrganizationId = organizationId,
                },
                Roles = [],
                Claims = [],
                Permissions = [],
            });
        }
    }

    private sealed class FixedTenantContext(Guid organizationId) : ITenantContext
    {
        public Guid CurrentOrganizationId => organizationId;
    }

    private sealed class PresetOrganizationScope : ITenantOrganizationScope
    {
        public Guid? OrganizationId => Scoped;

        public void Enter(Guid organizationId) => throw new NotSupportedException();
    }

    private static KernelCallerOrganization Caller(Guid? resolvedTo = null, bool resolve = false)
    {
        var caller = new KernelCallerOrganization();
        if (resolve) caller.Resolve(resolvedTo);
        return caller;
    }

    private static TenantOrganizationScope Entered(Guid organization)
    {
        var scope = new TenantOrganizationScope();
        scope.Enter(organization);
        return scope;
    }

    [Fact]
    public void KernelCallerOrganization_BeforeResolve_IsUnresolvedWithNoOrganization()
    {
        var caller = new KernelCallerOrganization();

        caller.IsResolved.Should().BeFalse();
        caller.OrganizationId.Should().BeNull();
    }

    [Fact]
    public void KernelCallerOrganization_Resolve_RecordsTheKernelsOrganization()
    {
        var caller = new KernelCallerOrganization();

        caller.Resolve(Own);

        caller.IsResolved.Should().BeTrue();
        caller.OrganizationId.Should().Be(Own);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KernelCallerOrganization_ResolveWithNoOrganization_IsResolvedToNull(bool empty)
    {
        var caller = new KernelCallerOrganization();

        caller.Resolve(empty ? Guid.Empty : null);

        caller.IsResolved.Should().BeTrue();
        caller.OrganizationId.Should().BeNull("the all-zero organization is no organization");
    }

    [Fact]
    public void KernelCallerOrganization_ResolvedTwice_KeepsTheLastAnswer()
    {
        var caller = new KernelCallerOrganization();

        caller.Resolve(Own);
        caller.Resolve(Other);
        caller.OrganizationId.Should().Be(Other);

        caller.Resolve(Guid.Empty);
        caller.OrganizationId.Should().BeNull();
        caller.IsResolved.Should().BeTrue();
    }

    [Fact]
    public void CurrentOrganizationId_TheCallersKernelOrganization_WinsOverTheEnteredScope() =>
        new KernelTenantContext(Caller(Own, resolve: true), Entered(Scoped)).CurrentOrganizationId.Should().Be(Own);

    [Fact]
    public void CurrentOrganizationId_TheCallersKernelOrganization_WithNoScopeService() =>
        new KernelTenantContext(Caller(Own, resolve: true)).CurrentOrganizationId.Should().Be(Own);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CurrentOrganizationId_ACallerWithoutAKernelOrganization_ResolvesToTheEnteredScope(bool resolved) =>
        new KernelTenantContext(Caller(Guid.Empty, resolve: resolved), Entered(Scoped)).CurrentOrganizationId.Should().Be(Scoped);

    [Fact]
    public void CurrentOrganizationId_NeitherAnOrganizationNorAnEnteredScope_IsEmpty() =>
        new KernelTenantContext(Caller(null, resolve: true), new TenantOrganizationScope()).CurrentOrganizationId.Should().Be(Guid.Empty);

    [Fact]
    public void CurrentOrganizationId_NoOrganizationAndNoScopeService_IsEmpty() =>
        new KernelTenantContext(Caller()).CurrentOrganizationId.Should().Be(Guid.Empty);

    [Fact]
    public void CurrentOrganizationId_ReadsTheCallerLive_SoAResolveAfterConstructionCounts()
    {
        var caller = Caller();
        var tenant = new KernelTenantContext(caller, Entered(Scoped));
        tenant.CurrentOrganizationId.Should().Be(Scoped);

        caller.Resolve(Own);

        tenant.CurrentOrganizationId.Should().Be(Own);
    }

    [Fact]
    public void AddKernelTenantContext_ReplacesEveryEarlierTenantContext()
    {
        var services = new ServiceCollection();
        services.AddScoped<ITenantContext>(_ => new FixedTenantContext(Other));
        services.AddSingleton<ITenantContext>(new FixedTenantContext(Other));

        services.AddKernelTenantContext();

        services.Should().ContainSingle(d => d.ServiceType == typeof(ITenantContext))
            .Which.Should().Match<ServiceDescriptor>(d =>
                d.Lifetime == ServiceLifetime.Scoped && d.ImplementationType == typeof(KernelTenantContext));
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().Should().BeOfType<KernelTenantContext>();
    }

    [Fact]
    public void AddKernelTenantContext_RegistersScopedCallerAndCoresOrganizationScope()
    {
        var services = new ServiceCollection();

        services.AddKernelTenantContext();

        services.Should().ContainSingle(d => d.ServiceType == typeof(KernelCallerOrganization))
            .Which.Lifetime.Should().Be(ServiceLifetime.Scoped);
        services.Should().ContainSingle(d => d.ServiceType == typeof(ITenantOrganizationScope))
            .Which.Should().Match<ServiceDescriptor>(d =>
                d.Lifetime == ServiceLifetime.Scoped && d.ImplementationType == typeof(TenantOrganizationScope));
    }

    [Fact]
    public void AddKernelTenantContext_CalledTwice_KeepsOneOfEachRegistration()
    {
        var services = new ServiceCollection();

        services.AddKernelTenantContext();
        services.AddKernelTenantContext();

        services.Count(d => d.ServiceType == typeof(ITenantContext)).Should().Be(1);
        services.Count(d => d.ServiceType == typeof(KernelCallerOrganization)).Should().Be(1);
        services.Count(d => d.ServiceType == typeof(ITenantOrganizationScope)).Should().Be(1);
    }

    [Fact]
    public void AddKernelTenantContext_KeepsAnEarlierOrganizationScope()
    {
        var services = new ServiceCollection();
        services.AddScoped<ITenantOrganizationScope, PresetOrganizationScope>();

        services.AddKernelTenantContext();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantOrganizationScope>().Should().BeOfType<PresetOrganizationScope>();
        scope.ServiceProvider.GetRequiredService<ITenantContext>().CurrentOrganizationId.Should().Be(Scoped);
    }

    [Fact]
    public void AddKernelTenantContext_EachScopeReadsItsOwnCallerAndEnteredScope()
    {
        using var provider = new ServiceCollection().AddKernelTenantContext().BuildServiceProvider(validateScopes: true);

        using var resolved = provider.CreateScope();
        resolved.ServiceProvider.GetRequiredService<KernelCallerOrganization>().Resolve(Own);
        using var entered = provider.CreateScope();
        entered.ServiceProvider.GetRequiredService<ITenantOrganizationScope>().Enter(Scoped);
        using var neither = provider.CreateScope();

        resolved.ServiceProvider.GetRequiredService<ITenantContext>().CurrentOrganizationId.Should().Be(Own);
        entered.ServiceProvider.GetRequiredService<ITenantContext>().CurrentOrganizationId.Should().Be(Scoped);
        neither.ServiceProvider.GetRequiredService<ITenantContext>().CurrentOrganizationId.Should().Be(Guid.Empty);
    }

    [Fact]
    public void AddKernelTenantContext_NullServices_Throws()
    {
        var act = () => KernelTenantContextExtensions.AddKernelTenantContext(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void UseKernelCallerOrganization_NullApp_Throws()
    {
        var act = () => KernelTenantContextExtensions.UseKernelCallerOrganization(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task UseKernelCallerOrganization_AnAuthenticatedCaller_IsResolvedFromTheKernelsAnswer()
    {
        var kernel = new StubGeoAuthorizationService(Own);
        using var host = await StartHostAsync(kernel);

        var observed = await GetAsync(host, "authenticated");

        observed.Should().Be(new Observed(IsResolved: true, Own, Own, ForwardedRequestAborted: true));
        kernel.Calls.Should().Be(1);
    }

    [Fact]
    public async Task UseKernelCallerOrganization_AnAuthenticatedCallerTheKernelGivesNoOrganization_IsResolvedToNone()
    {
        var kernel = new StubGeoAuthorizationService(null);
        using var host = await StartHostAsync(kernel);

        var observed = await GetAsync(host, "authenticated");

        observed.Should().Be(new Observed(IsResolved: true, null, Guid.Empty, ForwardedRequestAborted: true));
        kernel.Calls.Should().Be(1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("identityless")]
    public async Task UseKernelCallerOrganization_AnAnonymousRequest_NeverAsksTheKernel_AndStaysUnresolved(string? principal)
    {
        var kernel = new StubGeoAuthorizationService(Own);
        using var host = await StartHostAsync(kernel);

        var observed = await GetAsync(host, principal);

        observed.Should().Be(new Observed(IsResolved: false, null, Guid.Empty, ForwardedRequestAborted: false));
        kernel.Calls.Should().Be(0);
    }

    [Fact]
    public async Task UseKernelCallerOrganization_AKernelFailure_PropagatesWithoutRunningTheRestOfThePipeline()
    {
        var kernel = new StubGeoAuthorizationService(Own, new InvalidOperationException("kernel unavailable"));
        var reached = false;
        using var host = await StartHostAsync(kernel, () => reached = true);
        using var client = host.GetTestServer().CreateClient();

        var act = async () =>
        {
            using var request = Request("authenticated");
            using var response = await client.SendAsync(request);
        };

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("kernel unavailable");
        reached.Should().BeFalse();
        kernel.Calls.Should().Be(1);
    }

    private static Task<IHost> StartHostAsync(StubGeoAuthorizationService kernel, Action? onEndpoint = null) =>
        new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddSingleton<IGeoAuthorizationService>(kernel);
                    services.AddKernelTenantContext();
                });
                webHost.Configure(app =>
                {
                    app.Use(async (ctx, next) =>
                    {
                        ctx.User = ctx.Request.Headers[PrincipalHeader].ToString() switch
                        {
                            "authenticated" => new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", "caller-1")], "Test")),
                            "identityless" => new ClaimsPrincipal(),
                            _ => ctx.User,
                        };
                        await next(ctx);
                    });
                    app.UseKernelCallerOrganization();
                    app.Run(async ctx =>
                    {
                        onEndpoint?.Invoke();
                        var caller = ctx.RequestServices.GetRequiredService<KernelCallerOrganization>();
                        var tenant = ctx.RequestServices.GetRequiredService<ITenantContext>();
                        await ctx.Response.WriteAsJsonAsync(new Observed(
                            caller.IsResolved,
                            caller.OrganizationId,
                            tenant.CurrentOrganizationId,
                            kernel.Calls > 0 && kernel.LastToken == ctx.RequestAborted));
                    });
                });
            })
            .StartAsync();

    private static HttpRequestMessage Request(string? principal)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/", UriKind.Relative));
        if (principal is not null) request.Headers.Add(PrincipalHeader, principal);
        return request;
    }

    private static async Task<Observed> GetAsync(IHost host, string? principal)
    {
        using var client = host.GetTestServer().CreateClient();
        using var request = Request(principal);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Observed>())!;
    }
}
