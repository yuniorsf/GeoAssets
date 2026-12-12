using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.FieldService.Server;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>
/// XD01-650: the dispatcher's field-work order list (<c>GET /api/field-service/orders</c>) over a real (SQLite) order store —
/// the caller's organization's field-work orders only, by state, paged in the store, newest change first.
/// </summary>
public sealed class FieldWorkOrderListApiTests : IAsyncLifetime, IDisposable
{
    private static readonly Guid Coelba = Guid.Parse("c0e1ba00-0000-4000-8000-000000000650");
    private static readonly Guid Other = Guid.Parse("07e70000-0000-4000-8000-000000000650");
    private static readonly Guid Bimbo = Guid.Parse("b1b00000-0000-4000-8000-000000000650");
    private static readonly DateTime Seeded = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private TestServer _server = null!;

    private sealed class NoOpAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }

    private sealed record Summary(
        string Id, string OrderTypeId, string Status, Guid? ContractorOrganizationId, string? AssignedTo, byte[] RowVersion, List<FieldWorkBoqLine> BoqLines);

    private sealed record Page(List<Summary> Items, int TotalCount);

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        var host = await new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(ConfigureServices);
                webHost.Configure(ConfigureApp);
            })
            .StartAsync();
        _server = host.GetTestServer();
    }

    private void ConfigureServices(IServiceCollection services)
    {
        services.AddRouting();
        services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, NoOpAuthenticationHandler>("Test", _ => { });
        services.AddAuthorization(options => options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserAccessor>(sp => new ClaimsPrincipalCurrentUserAccessor(
            () => sp.GetRequiredService<IHttpContextAccessor>().HttpContext?.User,
            new ClaimMapping { ObjectIdClaimTypes = ["oid"], OrganizationIdClaimTypes = ["org_id"] }));
        services.AddScoped<ITenantContext, TokenClaimTenantContext>();
        services.AddOrderTypeRegistry(registry =>
        {
            FieldWorkOrderTypes.RegisterAll(registry);
            FtthDropInstallOrderTypes.RegisterAll(registry);
            CtoRepairOrderTypes.RegisterAll(registry);
        });
        services.AddDbContext<ServiceOrderDbContext>(options => options
            .UseSqlite(_connection)
            .ReplaceService<IModelCustomizer, RowVersionDefaultModelCustomizer>());
        services.AddScoped<IServiceOrderRepository>(sp => new EFServiceOrderRepository(
            sp.GetRequiredService<ServiceOrderDbContext>(), orderTypeRegistry: sp.GetRequiredService<OrderTypeRegistry>()));
        services.AddScoped<IServiceOrderPageReader, EFServiceOrderPageReader>();
    }

    private static void ConfigureApp(IApplicationBuilder app)
    {
        using (var scope = app.ApplicationServices.CreateScope())
            scope.ServiceProvider.GetRequiredService<ServiceOrderDbContext>().Database.EnsureCreated();

        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Headers.TryGetValue("X-Test-Org-Id", out var org))
                ctx.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("org_id", org.ToString()), new Claim("oid", "oid-dispatcher")], "TestScheme"));
            await next();
        });
        app.UseRouting();
        app.UseAuthorization();
        app.UseEndpoints(endpoints => endpoints.MapFieldWorkOrderListApi());
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        _server?.Dispose();
        _connection.Dispose();
    }

    private async Task SeedAsync(string id, string status, Guid organization, string orderTypeId = FieldWorkOrderTypes.FieldWorkId, int minutes = 0,
        Dictionary<string, string>? attributes = null)
    {
        var scope = _server.Services.CreateAsyncScope();
        await using var _ = scope.ConfigureAwait(false);
        await scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>().AddAsync(new ServiceOrder
        {
            Id = id,
            Title = id,
            OrderTypeId = orderTypeId,
            CreatedBy = "seed",
            Status = status,
            OrganizationId = organization,
            CreatedAt = Seeded.AddMinutes(minutes),
            Attributes = attributes ?? [],
        });
    }

    private HttpClient Client(Guid organization)
    {
        var client = _server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Org-Id", organization.ToString());
        return client;
    }

    private static async Task<Page> ReadAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync(new Uri($"/api/field-service/orders{query}", UriKind.Relative));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<Page>())!;
    }

    [Fact]
    public async Task TheCallersFieldWorkOrders_AreListedNewestFirst_WithoutOtherTypesOrOrganizations()
    {
        await SeedAsync("fw-old", FieldWorkStatus.Scheduled, Coelba, minutes: 1);
        await SeedAsync("fw-new", FieldWorkStatus.Dispatched, Coelba, minutes: 5, attributes: new(StringComparer.Ordinal)
        {
            [ServiceOrderBoqAttributes.ContractorOrganizationIdKey] = Bimbo.ToString(),
            [ServiceOrderBoqAttributes.BoqLinesKey] = """[{"itemCode":"US-EL-014","quantity":2.5}]""",
        });
        await SeedAsync("repair", FieldWorkStatus.Draft, Coelba, CtoRepairOrderTypes.CtoRepairId, minutes: 3);
        await SeedAsync("ftth", FtthDropInstallStatus.CrmSale, Coelba, FtthDropInstallOrderTypes.FtthDropInstallId, minutes: 9);
        await SeedAsync("theirs", FieldWorkStatus.Scheduled, Other, minutes: 7);

        var page = await ReadAsync(Client(Coelba), "");

        page.TotalCount.Should().Be(3);
        page.Items.Select(o => o.Id).Should().Equal("fw-new", "repair", "fw-old");
        page.Items[0].ContractorOrganizationId.Should().Be(Bimbo);
        page.Items[0].BoqLines.Should().ContainSingle().Which.Should().Be(new FieldWorkBoqLine("US-EL-014", 2.5m), "XD01-645");
        page.Items.Should().OnlyContain(o => o.RowVersion.Length > 0);
    }

    [Fact]
    public async Task AState_AndAPage_AreReadInTheStore()
    {
        for (var i = 0; i < 5; i++)
            await SeedAsync($"fw-{i}", FieldWorkStatus.Scheduled, Coelba, minutes: i);
        await SeedAsync("fw-dispatched", FieldWorkStatus.Dispatched, Coelba, minutes: 10);

        var second = await ReadAsync(Client(Coelba), "?status=Scheduled&page=2&pageSize=2");

        second.TotalCount.Should().Be(5);
        second.Items.Select(o => o.Id).Should().Equal("fw-2", "fw-1");
    }

    [Theory]
    [InlineData("?page=0")]
    [InlineData("?pageSize=0")]
    [InlineData("?pageSize=101")]
    public async Task AnOutOfRangePage_Is400(string query)
    {
        var response = await Client(Coelba).GetAsync(new Uri($"/api/field-service/orders{query}", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task WithoutAPrincipal_Is401()
    {
        var response = await _server.CreateClient().GetAsync(new Uri("/api/field-service/orders", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
