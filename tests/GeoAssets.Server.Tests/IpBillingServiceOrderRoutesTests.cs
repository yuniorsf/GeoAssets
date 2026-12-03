using System.Net;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.IpBilling.Server;
using GeoAssets.IpBilling.Workflow;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Server.Tests;

/// <summary>
/// XD01-562: IpBilling.Server serves the chassis' service-order routes under its own gateway prefix
/// (<see cref="IpBillingServerOrderTypes.WorkflowRoutePrefix"/>), where its published descriptors send the Web — so an
/// IP-billing order stored on this host is listed by its type and read by id there, behind <c>serviceorders:read</c>.
/// The host is wired like IpBilling.Server's chassis part: the IP-billing order types, the order rules, the permission
/// policies and a principal factory over the caller's own-organization grants (the kernel's answer in production).
/// </summary>
public sealed class IpBillingServiceOrderRoutesTests
{
    private const string TokenHeader = "X-Test-Token";
    private const string Reader = "reader";
    private const string NoPermission = "no-permission";
    private const string Base = IpBillingServerOrderTypes.ApiBaseRoute;

    private static readonly Guid Organization = new("1b0b0b0b-0000-4000-8000-000000000562");
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyDictionary<string, string[]> GrantedPermissions = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [Reader] = ["serviceorders:read"],
        [NoPermission] = [],
    };

    private static ServiceOrder Order(string id, string orderTypeId) => new()
    {
        Id = id,
        Title = id,
        OrderTypeId = orderTypeId,
        Status = ServiceOrderStatus.Draft,
        CreatedBy = "creator",
        OrganizationId = Organization,
        CreatedAt = Now.UtcDateTime.AddDays(-1),
    };

    private static async Task<IHost> StartAsync(CancellationToken ct)
    {
        var host = await new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddHttpContextAccessor();
                    services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
                    services.AddOrderTypeRegistry(IpBillingOrderTypes.RegisterAll);
                    services.AddSingleton<IOrderTypeRepository, FakeOrderTypeRepository>();
                    services.AddSingleton<FakeServiceOrderRepository>();
                    services.AddSingleton<IServiceOrderRepository>(sp => new ValidatingServiceOrderRepository(
                        sp.GetRequiredService<FakeServiceOrderRepository>(), sp.GetRequiredService<OrderTypeRegistry>()));
                    services.AddServiceOrderRules();
                    services.AddServiceOrderAuthorization();
                    services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, NoOpAuthenticationHandler>("Test", _ => { });
                    services.AddAuthorization(options =>
                        options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
                    services.AddGeoPermissionPolicies();
                    services.AddScoped<IGeoAuthorizationService, TokenAuthorizationService>();
                    services.AddSingleton<IOwnOrganizationGrantSource, NoGrants>();
                    services.AddScoped(sp => new ServerWorkflowPrincipalFactory(
                        sp.GetRequiredService<IGeoAuthorizationService>(), sp.GetRequiredService<IOwnOrganizationGrantSource>()));
                });
                webHost.Configure(app =>
                {
                    app.Use(async (context, next) =>
                    {
                        if (context.Request.Headers.TryGetValue(TokenHeader, out var token))
                        {
                            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                                [new Claim(ClaimTypes.NameIdentifier, token.ToString())], "TestScheme"));
                        }

                        await next();
                    });
                    app.UseRouting();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapServiceOrdersApi(IpBillingServerOrderTypes.WorkflowRoutePrefix));
                });
            })
            .StartAsync(ct);

        var orders = host.Services.GetRequiredService<FakeServiceOrderRepository>();
        await orders.AddAsync(Order("lev-1", IpBillingOrderTypes.LevantamentoId), ct);
        await orders.AddAsync(Order("fis-1", IpBillingOrderTypes.FiscalizacaoId), ct);
        return host;
    }

    private static HttpClient ClientFor(IHost host, string? token)
    {
        var client = host.GetTestServer().CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Add(TokenHeader, token);
        return client;
    }

    private static Uri U(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task GetByOrderType_OfAnIpBillingType_ListsTheStoredOrdersOfThatType()
    {
        var ct = CancellationToken.None;
        using var host = await StartAsync(ct);
        using var client = ClientFor(host, Reader);

        var response = await client.GetAsync(U($"{Base}/by-order-type/{IpBillingOrderTypes.LevantamentoId}"), ct);

        var orders = (await JsonAsync(response, ct)).EnumerateArray().ToList();
        orders.Select(o => o.GetProperty("id").GetString()).Should().Equal("lev-1");
        orders.Single().GetProperty("orderTypeId").GetString().Should().Be(IpBillingOrderTypes.LevantamentoId);
        await host.StopAsync(ct);
    }

    [Fact]
    public async Task GetById_OfAStoredIpBillingOrder_ReturnsIt()
    {
        var ct = CancellationToken.None;
        using var host = await StartAsync(ct);
        using var client = ClientFor(host, Reader);

        var order = await JsonAsync(await client.GetAsync(U($"{Base}/lev-1"), ct), ct);

        order.GetProperty("id").GetString().Should().Be("lev-1");
        order.GetProperty("orderTypeId").GetString().Should().Be(IpBillingOrderTypes.LevantamentoId);
        (await client.GetAsync(U($"{Base}/unknown"), ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await host.StopAsync(ct);
    }

    [Theory]
    [InlineData("/by-order-type/ip-levantamento")]
    [InlineData("/lev-1")]
    public async Task AnUnauthenticatedCall_Is401(string route)
    {
        var ct = CancellationToken.None;
        using var host = await StartAsync(ct);
        using var client = ClientFor(host, token: null);

        (await client.GetAsync(U(Base + route), ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await host.StopAsync(ct);
    }

    [Fact]
    public async Task ACallerWithoutServiceOrdersRead_Is403()
    {
        var ct = CancellationToken.None;
        using var host = await StartAsync(ct);
        using var client = ClientFor(host, NoPermission);

        (await client.GetAsync(U($"{Base}/lev-1"), ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await host.StopAsync(ct);
    }

    [Fact]
    public async Task TheKernelsOwnPrefix_IsNotServedByThisHost()
    {
        var ct = CancellationToken.None;
        using var host = await StartAsync(ct);
        using var client = ClientFor(host, Reader);

        (await client.GetAsync(U($"/api/workflow/service-orders/by-order-type/{IpBillingOrderTypes.LevantamentoId}"), ct))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        await host.StopAsync(ct);
    }

    private sealed class NoGrants : IOwnOrganizationGrantSource
    {
        public Task<IReadOnlyList<OrganizationGrant>> GetActiveGrantsForGranteeAsync(Guid granteeOrganizationId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<OrganizationGrant>>([]);
    }

    /// <summary>Answers for whoever the request's token names — the kernel's identity answer, in process.</summary>
    private sealed class TokenAuthorizationService(IHttpContextAccessor httpContext) : IGeoAuthorizationService
    {
        private string Token() =>
            httpContext.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("No authenticated test identity on this request.");

        public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default) =>
            Task.FromResult(GrantedPermissions.TryGetValue(Token(), out var codes) && codes.Contains(permissionCode, StringComparer.Ordinal));

        public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default) =>
            Task.FromResult(new AuthorizationContext
            {
                User = new AppUser
                {
                    Id = new Guid("00000000-0000-4000-8000-000000000562"),
                    Email = "reader@example.com",
                    DisplayName = "Reader",
                    OrganizationId = Organization,
                    CreatedAt = Now.UtcDateTime,
                },
                Roles = [],
                Claims = [],
                Permissions = GrantedPermissions.GetValueOrDefault(Token()) ?? [],
            });
    }
}
