using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Identity.Directory;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static GeoAssets.Server.Tests.OrderTargetsApiAssertions;

namespace GeoAssets.Server.Tests.DisplayNames;

/// <summary>
/// XD01-682: the chassis' service-order read routes (<c>MapServiceOrdersApi</c>) serve each order with its display names —
/// creator, assignee, organization, dispatches and actions — resolved through the host's
/// <see cref="IIdentityDisplayNameDirectory"/> in one call per response, and still serve the orders, unnamed, on a host that
/// registers no directory.
/// </summary>
public sealed class ServiceOrderRouteDisplayNamesTests
{
    private const string Read = "serviceorders:read";
    private const string Ada = "a0a0a0a0-0000-4000-8000-000000000682";
    private const string Eve = "e0e0e0e0-0000-4000-8000-000000000682";
    private static readonly Guid Coelba = new("c0c0c0c0-0000-4000-8000-000000000682");
    private static readonly Guid Isp = new("d0d0d0d0-0000-4000-8000-000000000682");
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static RecordingDisplayNameDirectory Directory() => new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Ada] = "Ada Lovelace", [Eve] = "Eve Field" },
        new Dictionary<Guid, string> { [Coelba] = "COELBA", [Isp] = "Fibra Rápida" });

    private static ServiceOrder Order(string id, string? parentOrderId = null)
    {
        var order = new ServiceOrder
        {
            Id = id,
            Title = id,
            OrderTypeId = "survey",
            Status = ServiceOrderStatus.Pending,
            CreatedBy = Ada,
            AssignedTo = Eve,
            OrganizationId = Coelba,
            ParentOrderId = parentOrderId,
            CreatedAt = Now.UtcDateTime.AddDays(-1),
        };
        order.Dispatches.Add(new OrderDispatch(Isp.ToString(), DispatchTargetType.Organization, Ada, Now.UtcDateTime));
        order.ActionLog.Add(new OrderActionLog(OrderAction.Dispatch, Ada, Now.UtcDateTime));
        order.ActionLog.Add(new OrderActionLog(OrderAction.Annotate, "bss-webhook", Now.UtcDateTime));
        return order;
    }

    private static void ShouldBeNamed(JsonElement order)
    {
        order.GetProperty("createdByName").GetString().Should().Be("Ada Lovelace");
        order.GetProperty("assignedToName").GetString().Should().Be("Eve Field");
        order.GetProperty("organizationName").GetString().Should().Be("COELBA");
        var dispatch = order.GetProperty("dispatches")[0];
        dispatch.GetProperty("targetDisplayName").GetString().Should().Be("Fibra Rápida");
        dispatch.GetProperty("dispatchedByName").GetString().Should().Be("Ada Lovelace");
        order.GetProperty("actionLog")[0].GetProperty("performedByName").GetString().Should().Be("Ada Lovelace");
        NameOf(order.GetProperty("actionLog")[1], "performedByName").Should().BeNull("a non-user actor has no display name");
    }

    private static string? NameOf(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [Fact]
    public async Task TheList_NamesEveryOrder_ThroughOneDirectoryCall()
    {
        var directory = Directory();
        await using var host = await Host.StartAsync(directory, Order("o-1"), Order("o-2"), Order("o-3"));

        var body = await host.GetAsync("service-orders");

        body.GetArrayLength().Should().Be(3);
        foreach (var order in body.EnumerateArray()) ShouldBeNamed(order);
        directory.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task AnOrderReadById_IsNamed()
    {
        var directory = Directory();
        await using var host = await Host.StartAsync(directory, Order("o-1"));

        ShouldBeNamed(await host.GetAsync("service-orders/o-1"));
        directory.Requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData("service-orders/roots")]
    [InlineData("service-orders/root/children")]
    [InlineData("service-orders/by-status/Pending")]
    [InlineData("service-orders/by-order-type/survey")]
    [InlineData("service-orders/by-creator/" + Ada)]
    [InlineData("service-orders/by-assignee/" + Eve)]
    public async Task TheFilteredLists_AreNamed_ThroughOneDirectoryCall(string path)
    {
        var directory = Directory();
        await using var host = await Host.StartAsync(directory, Order("root"), Order("child-1", "root"), Order("child-2", "root"));

        var body = await host.GetAsync(path);

        body.GetArrayLength().Should().BeGreaterThan(0);
        foreach (var order in body.EnumerateArray()) ShouldBeNamed(order);
        directory.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task AHostWithoutADirectory_ServesTheOrdersUnnamed()
    {
        await using var host = await Host.StartAsync(directory: null, Order("o-1"));

        var order = (await host.GetAsync("service-orders")).EnumerateArray().Single();

        order.GetProperty("id").GetString().Should().Be("o-1");
        NameOf(order, "createdByName").Should().BeNull();
        NameOf(order, "organizationName").Should().BeNull();
    }

    [Fact]
    public async Task AnEmptyList_CallsNoDirectory()
    {
        var directory = Directory();
        await using var host = await Host.StartAsync(directory);

        (await host.GetAsync("service-orders")).GetArrayLength().Should().Be(0);
        directory.Requests.Should().BeEmpty();
    }

    private sealed class Host : IAsyncDisposable
    {
        private readonly IHost _host;

        private Host(IHost host) => _host = host;

        public static async Task<Host> StartAsync(IIdentityDisplayNameDirectory? directory, params ServiceOrder[] orders)
        {
            var repository = new FakeServiceOrderRepository();
            foreach (var order in orders) await repository.AddAsync(order);

            var host = await new HostBuilder()
                .ConfigureWebHost(webHost =>
                {
                    webHost.UseTestServer();
                    webHost.ConfigureServices(services =>
                    {
                        services.AddRouting();
                        services.AddHttpContextAccessor();
                        services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
                        services.AddOrderTypeRegistry(registry => registry.Register(new OrderType { Id = "survey", DisplayName = "Survey" }));
                        services.AddSingleton<IOrderTypeRepository, FakeOrderTypeRepository>();
                        services.AddSingleton<IServiceOrderRepository>(repository);
                        services.AddServiceOrderRules();
                        services.AddScoped<ServerWorkflowPrincipalFactory>();
                        services.AddSingleton<IOrganizationGrantRepository, TestOrganizationGrantRepository>();
                        services.AddSingleton<IGeoAuthorizationService>(new CoelbaReader());
                        if (directory is not null) services.AddSingleton(directory);

                        services.AddAuthentication();
                        services.AddAuthorization(options =>
                            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
                        services.AddGeoAuthorizationPolicyBridge();
                    });
                    webHost.Configure(app =>
                    {
                        app.Use(async (context, next) =>
                        {
                            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "reader")], "TestScheme"));
                            await next();
                        });
                        app.UseRouting();
                        app.UseAuthorization();
                        app.UseEndpoints(endpoints => endpoints.MapServiceOrdersApi());
                    });
                })
                .StartAsync();

            return new Host(host);
        }

        public async Task<JsonElement> GetAsync(string path)
        {
            var server = _host.GetTestServer();
            using var client = server.CreateClient();
            client.BaseAddress = new Uri(server.BaseAddress, "api/workflow/");
            return await (await client.GetAsync(Path(path))).ReadJsonAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _host.StopAsync();
            _host.Dispose();
        }
    }

    /// <summary>A COELBA member who may read service orders.</summary>
    private sealed class CoelbaReader : IGeoAuthorizationService
    {
        private static readonly AuthorizationContext Context = new()
        {
            User = new AppUser
            {
                Id = new Guid("f0f0f0f0-0000-4000-8000-000000000682"),
                Email = "reader@example.test",
                DisplayName = "Reader",
                OrganizationId = Coelba,
                CreatedAt = Now.UtcDateTime.AddMonths(-1),
            },
            Roles = [],
            Claims = [],
            Permissions = [Read],
        };

        public Task<bool> IsInRoleAsync(string roleName, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> HasClaimAsync(string claimType, string? claimValue = null, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> EvaluatePolicyAsync(string policyName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> EvaluatePolicyAsync(AppPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken ct = default) =>
            Task.FromResult(Context.Permissions.Contains(permissionCode, StringComparer.Ordinal));
        public Task<AuthorizationContext> GetAuthorizationContextAsync(CancellationToken ct = default) => Task.FromResult(Context);
    }
}
