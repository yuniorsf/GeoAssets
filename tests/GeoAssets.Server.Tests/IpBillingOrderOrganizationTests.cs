using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using FluentAssertions;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.IpBilling.Server;
using GeoAssets.IpBilling.Workflow;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Hosting;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Server.Tests;

/// <summary>
/// XD01-561: <c>POST /api/ip-billing/orders</c> stores the new order under the caller's organization as the kernel answers it
/// (<see cref="KernelTenantContextExtensions.UseKernelCallerOrganization"/> → <see cref="KernelTenantContext"/>) — the
/// organization the host's row-level security is stamped with — instead of the all-zero organization it stored before.
/// </summary>
public sealed class IpBillingOrderOrganizationTests
{
    private static readonly Guid OrganizationA = new("a1a1a1a1-0000-4000-8000-000000000561");

    private const string PrincipalHeader = "X-Test-Principal";

    private sealed class StubGeoAuthorizationService(Guid? organizationId) : IGeoAuthorizationService
    {
        public int Calls { get; private set; }

        public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default)
        {
            Calls++;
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

    private sealed class RecordingOrderRepository : IServiceOrderRepository
    {
        public List<ServiceOrder> Added { get; } = [];

        public event EventHandler<IServiceOrder>? OrderAdded { add { } remove { } }
        public event EventHandler<IServiceOrder>? OrderUpdated { add { } remove { } }
        public event EventHandler<(IServiceOrder Order, string Previous)>? OrderStatusChanged { add { } remove { } }
        public event EventHandler<string>? OrderDeleted { add { } remove { } }

        public Task AddAsync(IServiceOrder order, CancellationToken ct = default)
        {
            Added.Add((ServiceOrder)order);
            return Task.CompletedTask;
        }

        public Task<IServiceOrder?> GetByIdAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetRootsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetChildrenAsync(string parentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IServiceOrder?> GetParentAsync(string childId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByStatusAsync(string status, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByAssigneeAsync(string userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByCreatorAsync(string userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByOrderTypeAsync(string orderTypeId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetByDateRangeAsync(DateTime from, DateTime toExclusive, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IServiceOrder>> GetDispatchedToAsync(string targetId, DispatchTargetType targetType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(IServiceOrder order, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AppendDispatchAsync(string orderId, OrderDispatch dispatch, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AppendActionAsync(string orderId, OrderActionLog entry, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task PostOrder_ACallerTheKernelPlacesInAnOrganization_StoresTheOrderUnderIt()
    {
        var kernel = new StubGeoAuthorizationService(OrganizationA);
        var orders = new RecordingOrderRepository();
        using var host = await StartHostAsync(kernel, orders);

        var (status, created) = await PostOrderAsync(host, authenticated: true);

        status.Should().Be(HttpStatusCode.Created);
        created.OrganizationId.Should().Be(OrganizationA);
        orders.Added.Should().ContainSingle().Which.Should().Match<ServiceOrder>(o =>
            o.Id == created.Id && o.OrganizationId == OrganizationA && o.OrderTypeId == IpBillingOrderTypes.LevantamentoId);
        kernel.Calls.Should().Be(1);
    }

    [Fact]
    public async Task PostOrder_ACallerTheKernelGivesNoOrganization_StoresTheOrderWithNone()
    {
        var kernel = new StubGeoAuthorizationService(null);
        var orders = new RecordingOrderRepository();
        using var host = await StartHostAsync(kernel, orders);

        var (status, created) = await PostOrderAsync(host, authenticated: true);

        status.Should().Be(HttpStatusCode.Created);
        created.OrganizationId.Should().Be(Guid.Empty);
        orders.Added.Should().ContainSingle().Which.OrganizationId.Should().Be(Guid.Empty);
        kernel.Calls.Should().Be(1);
    }

    [Fact]
    public async Task PostOrder_AnAnonymousRequest_NeverAsksTheKernel_AndStoresTheOrderWithNoOrganization()
    {
        var kernel = new StubGeoAuthorizationService(OrganizationA);
        var orders = new RecordingOrderRepository();
        using var host = await StartHostAsync(kernel, orders);

        var (status, created) = await PostOrderAsync(host, authenticated: false);

        status.Should().Be(HttpStatusCode.Created);
        created.OrganizationId.Should().Be(Guid.Empty);
        orders.Added.Should().ContainSingle().Which.OrganizationId.Should().Be(Guid.Empty);
        kernel.Calls.Should().Be(0);
    }

    private static async Task<(HttpStatusCode Status, ServiceOrder Created)> PostOrderAsync(IHost host, bool authenticated)
    {
        using var client = host.GetTestServer().CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/ip-billing/orders", UriKind.Relative))
        {
            Content = JsonContent.Create(new IpBillingRestApiExtensions.CreateOrderRequest(
                IpBillingOrderTypes.LevantamentoId, "Levantamento", "3550308", "2026-12", null, "tester")),
        };
        if (authenticated) request.Headers.Add(PrincipalHeader, "authenticated");

        using var response = await client.SendAsync(request);
        var created = await response.Content.ReadFromJsonAsync<ServiceOrder>();
        return (response.StatusCode, created!);
    }

    private static Task<IHost> StartHostAsync(StubGeoAuthorizationService kernel, RecordingOrderRepository orders) =>
        new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero)));
                    services.AddOrderTypeRegistry(IpBillingOrderTypes.RegisterAll);
                    services.AddSingleton<IServiceOrderRepository>(sp =>
                        new ValidatingServiceOrderRepository(orders, sp.GetRequiredService<OrderTypeRegistry>()));
                    services.AddSingleton<IGeoAuthorizationService>(kernel);
                    services.AddKernelTenantContext();
                });
                webHost.Configure(app =>
                {
                    app.Use(async (ctx, next) =>
                    {
                        if (ctx.Request.Headers.ContainsKey(PrincipalHeader))
                            ctx.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", "caller-1")], "Test"));
                        await next(ctx);
                    });
                    app.UseKernelCallerOrganization();
                    app.UseRouting();
                    app.UseEndpoints(endpoints => endpoints.MapIpBillingApi());
                });
            })
            .StartAsync();
}
