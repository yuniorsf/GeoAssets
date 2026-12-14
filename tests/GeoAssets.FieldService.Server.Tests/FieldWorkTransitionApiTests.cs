using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.FieldService.Server;
using GeoAssets.Identity.Authentication;
using GeoAssets.Workflow;
using GeoAssets.FieldService.Contractors;
using GeoAssets.Integrations.Erp.Totvs;
using GeoAssets.FieldService.FieldWork;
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
/// Integration coverage for <c>FieldWorkTransitionRestApiExtensions</c> (XD01-295) — the HTTP
/// façade, its tenant/concurrency/error mapping, and the bypass-prevention check for
/// Inspected/ConflictReview. <c>FieldWorkOrderTransitioner</c>/<c>CompositeFieldWorkTransitionGuard</c>'s
/// own guard logic is already proven end-to-end in
/// <c>GeoAssets.Workflow.Tests.FieldWork.FieldWorkOrderTransitionerTests</c>/
/// <c>CompositeFieldWorkTransitionGuardTests</c> — this file does not re-prove that, only that
/// this endpoint actually reaches it and maps outcomes to the right HTTP responses.
/// Same test-harness shape as <see cref="FieldWorkInspectionApiTests"/>.
/// </summary>
public sealed class FieldWorkTransitionApiTests : IAsyncLifetime, IDisposable
{
    private const string OrganizationClaimType = "org_id";
    private static readonly Guid TenantA = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid TenantB = Guid.Parse("88888888-8888-8888-8888-888888888888");
    private static readonly GeoPoint AssetLocation = new(-46.633, -23.55);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly TestAssetProvider _assetProvider = new();
    private readonly FakeAssetProximityQuery _proximityQuery;
    private TestServer _server = null!;

    public FieldWorkTransitionApiTests() => _proximityQuery = new FakeAssetProximityQuery(_assetProvider);

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync().ConfigureAwait(false);
        await BuildServerAsync().ConfigureAwait(false);
    }

    private sealed class NoOpAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            => Task.FromResult(AuthenticateResult.NoResult());
    }

    private async Task BuildServerAsync()
    {
        var host = await new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddAuthentication("Test")
                        .AddScheme<AuthenticationSchemeOptions, NoOpAuthenticationHandler>("Test", _ => { });
                    services.AddAuthorization(options =>
                        options.FallbackPolicy = new AuthorizationPolicyBuilder()
                            .RequireAuthenticatedUser()
                            .Build());

                    services.AddHttpContextAccessor();
                    services.AddScoped<ICurrentUserAccessor>(sp =>
                        new ClaimsPrincipalCurrentUserAccessor(
                            () => sp.GetRequiredService<IHttpContextAccessor>().HttpContext?.User,
                            new ClaimMapping
                            {
                                ObjectIdClaimTypes = [ClaimTypes.NameIdentifier],
                                OrganizationIdClaimTypes = [OrganizationClaimType],
                            }));
                    services.AddScoped<ITenantContext, TokenClaimTenantContext>();
                    services.AddServiceOrderRules();
                    services.AddScoped<IMirroredCrossOrganizationEntitlements, EFMirroredCrossOrganizationEntitlements>();
                    services.AddFieldServiceCrossOrganizationAccess();

                    services.AddOrderTypeRegistry(FieldWorkOrderTypes.RegisterAll);
                    services.AddDbContext<ServiceOrderDbContext>(options => options
                        .UseSqlite(_connection)
                        .ReplaceService<IModelCustomizer, RowVersionDefaultModelCustomizer>());
                    services.AddSingleton<IAssetProvider>(_assetProvider);
                    services.AddSingleton<IAssetProximityQuery>(_proximityQuery);
                    services.AddScoped<IServiceOrderRepository>(sp =>
                        new ValidatingServiceOrderRepository(
                            new EFServiceOrderRepository(sp.GetRequiredService<ServiceOrderDbContext>(), sp.GetRequiredService<IAssetProvider>(), sp.GetRequiredService<OrderTypeRegistry>()),
                            sp.GetRequiredService<OrderTypeRegistry>()));
                    services.AddSingleton(TimeProvider.System);
                    services.AddSingleton<IOrderUsCatalogCodes>(new FakeOrderUsCatalogCodes("US-EL-014", "US-EL-020"));
                    services.AddSingleton<PhotoGatingRuleRegistry>();
                    services.AddScoped<GeofenceArrivalTransitionGuard>();
                    services.AddScoped<SafetyChecklistTransitionGuard>();
                    services.AddScoped<PhotoGatingTransitionGuard>();
                    services.AddSingleton<ITechnicianComplianceRepository, InMemoryTechnicianComplianceRepository>();
                    services.AddScoped<TechnicianComplianceTransitionGuard>();
                    services.AddScoped<IFieldWorkTransitionGuard>(sp => new CompositeFieldWorkTransitionGuard(
                        sp.GetRequiredService<GeofenceArrivalTransitionGuard>(),
                        sp.GetRequiredService<SafetyChecklistTransitionGuard>(),
                        sp.GetRequiredService<PhotoGatingTransitionGuard>(),
                        sp.GetRequiredService<TechnicianComplianceTransitionGuard>()));
                });
                webHost.Configure(app =>
                {
                    using (var scope = app.ApplicationServices.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<ServiceOrderDbContext>();
                        db.Database.EnsureCreated();

                        // Same SQLite RowVersion-on-UPDATE trigger as FieldWorkInspectionApiTests —
                        // SQLite has no native auto-updating rowversion column.
                        db.Database.ExecuteSqlRaw("""
                            CREATE TRIGGER ServiceOrders_RowVersion_Update AFTER UPDATE ON ServiceOrders
                            BEGIN
                                UPDATE ServiceOrders SET RowVersion = randomblob(8) WHERE rowid = NEW.rowid;
                            END;
                            """);
                    }

                    app.Use(async (ctx, next) =>
                    {
                        if (ctx.Request.Headers.TryGetValue("X-Test-Org-Id", out var orgId))
                            ctx.User = new ClaimsPrincipal(new ClaimsIdentity(
                                [new Claim(OrganizationClaimType, orgId.ToString()), new Claim(ClaimTypes.NameIdentifier, "crew-1")], "TestScheme"));
                        await next();
                    });
                    app.UseRouting();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapFieldWorkTransitionApi());
                });
            })
            .StartAsync();

        _server = host.GetTestServer();
    }

    private async Task<ServiceOrder> SeedOrderAsync(Guid organizationId, string id, string status, string orderTypeId = FieldWorkOrderTypes.FieldWorkId, string? targetFeatureId = null)
    {
        using var scope = _server.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>();

        var order = new ServiceOrder
        {
            Id = id,
            Title = $"Order {id}",
            OrderTypeId = orderTypeId,
            CreatedBy = "crew-1",
            Status = status,
            OrganizationId = organizationId,
            CreatedAt = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
            Features = targetFeatureId is null ? [] : [new GeoFeature { Id = targetFeatureId, Geometry = AssetLocation }],
        };
        await repo.AddAsync(order).ConfigureAwait(false);
        return (ServiceOrder)(await repo.GetByIdAsync(id).ConfigureAwait(false))!;
    }

    private HttpClient CreateClient(Guid tenant)
    {
        var client = _server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Org-Id", tenant.ToString());
        return client;
    }

    private static Uri TransitionUri(string orderId) => new($"/api/field-service/orders/{orderId}/field-work-transition", UriKind.Relative);

    private sealed record Request(string NewStatus, byte[] RowVersion, Dictionary<string, string>? Attributes = null, double? DeviceLongitude = null, double? DeviceLatitude = null, string? IdempotencyKey = null);

    [Fact]
    public async Task UnguardedEdge_DispatchedToEnRoute_Succeeds()
    {
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.Dispatched);

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("order-1"), new Request(FieldWorkStatus.EnRoute, order.RowVersion));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GeofenceGuardedEdge_DeviceWithinTolerance_Succeeds()
    {
        _assetProvider.Add(new GeoFeature { Id = "asset-1", Geometry = AssetLocation });
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.EnRoute, targetFeatureId: "asset-1");

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("order-1"),
            new Request(FieldWorkStatus.OnSite, order.RowVersion, DeviceLongitude: AssetLocation.Longitude, DeviceLatitude: AssetLocation.Latitude));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GeofenceGuardedEdge_DeviceFarAway_Returns400()
    {
        _assetProvider.Add(new GeoFeature { Id = "asset-1", Geometry = AssetLocation });
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.EnRoute, targetFeatureId: "asset-1");

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("order-1"),
            new Request(FieldWorkStatus.OnSite, order.RowVersion, DeviceLongitude: AssetLocation.Longitude, DeviceLatitude: AssetLocation.Latitude + 1));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GeofenceGuardedEdge_CoreUnavailable_Returns503ProblemAndFailsClosed()
    {
        _assetProvider.Add(new GeoFeature { Id = "asset-1", Geometry = AssetLocation });
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.EnRoute, targetFeatureId: "asset-1");
        _proximityQuery.Failure = new GeoCoreUnavailableException("core is down");

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("order-1"),
            new Request(FieldWorkStatus.OnSite, order.RowVersion, DeviceLongitude: AssetLocation.Longitude, DeviceLatitude: AssetLocation.Latitude));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("type").GetString().Should().Be(GeoCoreUnavailableException.ProblemCode);
        problem.RootElement.GetProperty("code").GetString().Should().Be("geocore.unavailable");
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(503);
        _proximityQuery.Calls.Should().Be(1);

        using var scope = _server.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>();
        var reloaded = await repo.GetByIdAsync("order-1");
        reloaded!.Status.Should().Be(FieldWorkStatus.EnRoute, "the arrival must be refused, never silently allowed, while the core is unreachable");
    }

    [Fact]
    public async Task GeofenceGuardedEdge_CoreUnavailableThenRecovers_SucceedsOnRetry()
    {
        _assetProvider.Add(new GeoFeature { Id = "asset-1", Geometry = AssetLocation });
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.EnRoute, targetFeatureId: "asset-1");
        var request = new Request(FieldWorkStatus.OnSite, order.RowVersion, DeviceLongitude: AssetLocation.Longitude, DeviceLatitude: AssetLocation.Latitude);
        using var client = CreateClient(TenantA);

        _proximityQuery.Failure = new GeoCoreUnavailableException();
        var failed = await client.PostAsJsonAsync(TransitionUri("order-1"), request);
        _proximityQuery.Failure = null;
        var retried = await client.PostAsJsonAsync(TransitionUri("order-1"), request);

        failed.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        retried.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GeofenceGuardedEdge_MissingDevicePoint_Returns400()
    {
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.EnRoute);

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("order-1"), new Request(FieldWorkStatus.OnSite, order.RowVersion));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SafetyGuardedEdge_UnrestrictedOrderType_StartsWorkWithNoAttributes()
    {
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.OnSite);

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("order-1"), new Request(FieldWorkStatus.InProgress, order.RowVersion));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    /// Proves the endpoint's own "merge Attributes into the order before evaluating the
    /// transition" mechanics, independent of any gate — a real, schema-gated checklist type
    /// (e.g. <c>SafetyChecklistSchemas.BuildElectricalOrderType</c>) can't be exercised
    /// end-to-end here: <c>ValidatingServiceOrderRepository.AddAsync</c>/<c>UpdateAsync</c>
    /// validate the full attribute schema on every write including the seed below, so this test
    /// deliberately uses the plain, schema-less registered type (see <c>Program.cs</c>'s own
    /// note on why no schema-gated type is registered on this host) and asserts only that the
    /// submitted attribute round-trips, not that any gate reacted to it.
    /// </summary>
    [Fact]
    public async Task SubmittedAttributes_AreMergedAndPersistedBeforeTransition()
    {
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.OnSite);
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal) { ["checklistSubmittedAtUtc"] = "2026-11-10T12:00:00Z" };

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("order-1"), new Request(FieldWorkStatus.InProgress, order.RowVersion, attributes));

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var scope = _server.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>();
        var reloaded = await repo.GetByIdAsync("order-1");
        reloaded!.Attributes.Should().Contain("checklistSubmittedAtUtc", "2026-11-10T12:00:00Z");
    }

    /// <summary>XD01-673: BoQ lines recorded while the work is in progress — a same-status action — are stored as sent.</summary>
    [Fact]
    public async Task BoqLines_RecordedInProgress_AreStored()
    {
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.InProgress);
        const string lines = """[{"itemCode":"US-EL-014","quantity":2}]""";

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("order-1"),
            new Request(FieldWorkStatus.InProgress, order.RowVersion, new Dictionary<string, string>(StringComparer.Ordinal) { ["boqLines"] = lines }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var scope = _server.Services.CreateScope();
        var reloaded = await scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>().GetByIdAsync("order-1");
        reloaded!.Attributes.Should().Contain("boqLines", lines);
    }

    /// <summary>XD01-673: unacceptable BoQ lines are refused with the reason, and nothing is written.</summary>
    [Theory]
    [InlineData(FieldWorkStatus.InProgress, "not json", "not a list")]
    [InlineData(FieldWorkStatus.InProgress, """[{"itemCode":"US-EL-014","quantity":0}]""", "greater than zero")]
    [InlineData(FieldWorkStatus.OnSite, """[{"itemCode":"US-EL-014","quantity":1}]""", "only while the work is in progress")]
    public async Task BoqLines_Unacceptable_Returns400WithTheReason_AndWritesNothing(string status, string lines, string reason)
    {
        var order = await SeedOrderAsync(TenantA, "order-1", status);

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("order-1"),
            new Request(status, order.RowVersion, new Dictionary<string, string>(StringComparer.Ordinal) { ["boqLines"] = lines }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain(reason);
        using var scope = _server.Services.CreateScope();
        var reloaded = await scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>().GetByIdAsync("order-1");
        reloaded!.Attributes.Should().NotContainKey("boqLines");
        reloaded.RowVersion.Should().Equal(order.RowVersion);
    }

    /// <summary>XD01-674: codes not in the order's US catalog are refused, named, and nothing is written.</summary>
    [Fact]
    public async Task BoqLines_WithCodesNotInTheOrdersCatalog_Returns400NamingThem_AndWritesNothing()
    {
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.InProgress);
        const string lines = """[{"itemCode":"US-EL-014","quantity":1},{"itemCode":"US-XX-001","quantity":2},{"itemCode":"US-XX-002","quantity":3}]""";

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("order-1"),
            new Request(FieldWorkStatus.InProgress, order.RowVersion, new Dictionary<string, string>(StringComparer.Ordinal) { ["boqLines"] = lines }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("US-XX-001, US-XX-002").And.NotContain("US-EL-014");
        using var scope = _server.Services.CreateScope();
        var reloaded = await scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>().GetByIdAsync("order-1");
        reloaded!.Attributes.Should().NotContainKey("boqLines");
        reloaded.RowVersion.Should().Equal(order.RowVersion);
    }

    [Theory]
    [InlineData(FieldWorkStatus.Inspected)]
    [InlineData(FieldWorkStatus.ConflictReview)]
    public async Task SupervisorOnlyStatus_Returns400(string status)
    {
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.Completed);

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("order-1"), new Request(status, order.RowVersion));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var scope = _server.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>();
        var reloaded = await repo.GetByIdAsync("order-1");
        reloaded!.Status.Should().Be(FieldWorkStatus.Completed, "the bypass-prevention check must reject before any repository write");
    }

    [Fact]
    public async Task UnknownOrderId_Returns404()
    {
        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("does-not-exist"), new Request(FieldWorkStatus.EnRoute, new byte[8]));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DifferentTenantsOrder_Returns404NotDisclosingExistence()
    {
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.Dispatched);

        using var attackerClient = CreateClient(TenantB);
        var response = await attackerClient.PostAsJsonAsync(TransitionUri("order-1"), new Request(FieldWorkStatus.EnRoute, order.RowVersion));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task StaleRowVersion_Returns409AndLeavesStateUnchanged()
    {
        await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.Dispatched);
        var staleRowVersion = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("order-1"), new Request(FieldWorkStatus.EnRoute, staleRowVersion));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var scope = _server.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>();
        var reloaded = await repo.GetByIdAsync("order-1");
        reloaded!.Status.Should().Be(FieldWorkStatus.Dispatched);
    }

    [Fact]
    public async Task StructurallyIllegalEdge_Returns400()
    {
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.Draft);

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(TransitionUri("order-1"), new Request(FieldWorkStatus.Completed, order.RowVersion));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private sealed record Response(string ServiceOrderId, string Status, byte[] RowVersion, bool Duplicate = false);

    private async Task<ServiceOrder> ReloadAsync(string id)
    {
        using var scope = _server.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>();
        return (ServiceOrder)(await repo.GetByIdAsync(id))!;
    }

    /// <summary>XD01-640: Dispatched → EnRoute → OnSite → InProgress → Completed, each with the RowVersion the last answered.</summary>
    private static async Task WorkThroughToCompletedAsync(HttpClient client, ServiceOrder order)
    {
        var rowVersion = order.RowVersion;
        foreach (var status in new[] { FieldWorkStatus.EnRoute, FieldWorkStatus.OnSite, FieldWorkStatus.InProgress, FieldWorkStatus.Completed })
        {
            var request = string.Equals(status, FieldWorkStatus.OnSite, StringComparison.Ordinal)
                ? new Request(status, rowVersion, DeviceLongitude: AssetLocation.Longitude, DeviceLatitude: AssetLocation.Latitude)
                : new Request(status, rowVersion);
            var response = await client.PostAsJsonAsync(TransitionUri(order.Id), request);
            response.StatusCode.Should().Be(HttpStatusCode.OK, "{0} must be applied", status);
            rowVersion = (await response.Content.ReadFromJsonAsync<Response>())!.RowVersion;
        }
    }

    [Fact]
    public async Task ATransitionToCompleted_StampsCompletedAt_AtTheCompletionsTime()
    {
        _assetProvider.Add(new GeoFeature { Id = "asset-1", Geometry = AssetLocation });
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.Dispatched, targetFeatureId: "asset-1");
        using var client = CreateClient(TenantA);

        await WorkThroughToCompletedAsync(client, order);

        var completed = await ReloadAsync("order-1");
        completed.Status.Should().Be(FieldWorkStatus.Completed);
        completed.CompletedAt.Should().NotBeNull();
        completed.CompletedAt.Should().Be(completed.ActionLog.Single(e => string.Equals(e.ResultingStatus, FieldWorkStatus.Completed, StringComparison.Ordinal)).PerformedAt);
    }

    [Fact]
    public async Task EachAppliedTransition_AddsOneActionLogEntry_WithWhoFromToAndWhen()
    {
        _assetProvider.Add(new GeoFeature { Id = "asset-1", Geometry = AssetLocation });
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.Dispatched, targetFeatureId: "asset-1");
        using var client = CreateClient(TenantA);

        await WorkThroughToCompletedAsync(client, order);

        var log = (await ReloadAsync("order-1")).ActionLog.OrderBy(e => e.PerformedAt).ToList();
        log.Should().HaveCount(4);
        log.Select(e => e.ResultingStatus).Should().Equal(
            FieldWorkStatus.EnRoute, FieldWorkStatus.OnSite, FieldWorkStatus.InProgress, FieldWorkStatus.Completed);
        log.Select(e => e.Comment).Should().Equal(
            "Dispatched → EnRoute", "EnRoute → OnSite", "OnSite → InProgress", "InProgress → Completed");
        log.Select(e => e.Action).Should().Equal(OrderAction.Accept, OrderAction.Execute, OrderAction.Execute, OrderAction.Complete);
        log.Should().OnlyContain(e => string.Equals(e.PerformedBy, "crew-1", StringComparison.Ordinal) && e.PerformedAt != default);
    }

    [Fact]
    public async Task ARefusedTransition_AddsNoActionLogEntry_AndChangesNothing()
    {
        _assetProvider.Add(new GeoFeature { Id = "asset-1", Geometry = AssetLocation });
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.EnRoute, targetFeatureId: "asset-1");
        using var client = CreateClient(TenantA);

        var farAway = await client.PostAsJsonAsync(TransitionUri("order-1"),
            new Request(FieldWorkStatus.OnSite, order.RowVersion, DeviceLongitude: AssetLocation.Longitude, DeviceLatitude: AssetLocation.Latitude + 1));
        var stale = await client.PostAsJsonAsync(TransitionUri("order-1"),
            new Request(FieldWorkStatus.Cancelled, [1, 2, 3, 4, 5, 6, 7, 8]));
        var supervisorOnly = await client.PostAsJsonAsync(TransitionUri("order-1"), new Request(FieldWorkStatus.Inspected, order.RowVersion));

        farAway.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        supervisorOnly.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var reloaded = await ReloadAsync("order-1");
        reloaded.Status.Should().Be(FieldWorkStatus.EnRoute);
        reloaded.ActionLog.Should().BeEmpty();
        reloaded.CompletedAt.Should().BeNull();
    }

    [Fact]
    public async Task AReplayedAction_WithTheKeyLastApplied_IsADuplicate_ChangesNothing_EvenWithAStaleRowVersion()
    {
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.Dispatched);
        using var client = CreateClient(TenantA);
        var first = await client.PostAsJsonAsync(TransitionUri("order-1"), new Request(FieldWorkStatus.EnRoute, order.RowVersion, IdempotencyKey: "action-1"));
        var applied = (await first.Content.ReadFromJsonAsync<Response>())!;
        applied.Duplicate.Should().BeFalse();

        var replay = await client.PostAsJsonAsync(TransitionUri("order-1"), new Request(FieldWorkStatus.EnRoute, order.RowVersion, IdempotencyKey: "action-1"));

        replay.StatusCode.Should().Be(HttpStatusCode.OK, "the device never saw the first answer, and its RowVersion is the one it had then");
        var duplicate = (await replay.Content.ReadFromJsonAsync<Response>())!;
        duplicate.Duplicate.Should().BeTrue();
        duplicate.RowVersion.Should().Equal(applied.RowVersion);
        var stored = await ReloadAsync("order-1");
        stored.Status.Should().Be(FieldWorkStatus.EnRoute);
        stored.ActionLog.Should().ContainSingle("a replay writes no second entry");
        stored.Attributes.Should().Contain(FieldWorkTransitionRestApiExtensions.LastActionKeyAttribute, "action-1");
    }

    [Fact]
    public async Task TheNextAction_WithANewKey_IsApplied()
    {
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.Dispatched);
        using var client = CreateClient(TenantA);
        var first = (await (await client.PostAsJsonAsync(TransitionUri("order-1"), new Request(FieldWorkStatus.EnRoute, order.RowVersion, IdempotencyKey: "action-1")))
            .Content.ReadFromJsonAsync<Response>())!;

        var next = await client.PostAsJsonAsync(TransitionUri("order-1"), new Request(FieldWorkStatus.Cancelled, first.RowVersion, IdempotencyKey: "action-2"));

        next.StatusCode.Should().Be(HttpStatusCode.OK);
        (await next.Content.ReadFromJsonAsync<Response>())!.Duplicate.Should().BeFalse();
        var stored = await ReloadAsync("order-1");
        stored.Status.Should().Be(FieldWorkStatus.Cancelled);
        stored.ActionLog.Should().HaveCount(2);
        stored.Attributes.Should().Contain(FieldWorkTransitionRestApiExtensions.LastActionKeyAttribute, "action-2");
    }

    [Fact]
    public async Task ASameStateAction_RecordsItsAttributes_WithoutMovingTheOrder()
    {
        var order = await SeedOrderAsync(TenantA, "order-1", FieldWorkStatus.InProgress);
        var measurements = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["measurements"] = """[{"key":"groundResistance","value":4.2,"unit":"ohm","takenAtUtc":"2026-12-11T10:00:00Z"}]""",
        };
        using var client = CreateClient(TenantA);

        var response = await client.PostAsJsonAsync(TransitionUri("order-1"),
            new Request(FieldWorkStatus.InProgress, order.RowVersion, measurements, IdempotencyKey: "measure-1"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var stored = await ReloadAsync("order-1");
        stored.Status.Should().Be(FieldWorkStatus.InProgress);
        stored.Attributes.Should().ContainKey("measurements");
        stored.ActionLog.Should().ContainSingle().Which.Comment.Should().Be("InProgress → InProgress");
    }

    [Fact]
    public async Task NoAuthenticatedPrincipal_Returns401()
    {
        using var client = _server.CreateClient();

        var response = await client.PostAsJsonAsync(TransitionUri("order-1"), new Request(FieldWorkStatus.EnRoute, new byte[8]));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    public Task DisposeAsync()
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _server.Dispose();
        _connection.Dispose();
    }
}
