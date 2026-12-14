using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.FieldService.Persistence;
using GeoAssets.FieldService.Server;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using GeoAssets.Workflow.Persistence.Outbox;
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
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>
/// XD01-641's acceptance over the real routes: COELBA (the distributor) dispatches a field-work order to a technician of
/// BIMBO (a contractor holding COELBA's grant for field-work orders under scope "bimbo"); BIMBO's technician then pulls
/// it on sync and transitions it, while COELBA's undispatched order and the one dispatched to another contractor (TOPO,
/// scope "topo") stay out of their reach — and BIMBO's order out of TOPO's. Grants reach FieldService's mirror through
/// the real sync worker from a fake kernel feed, as in <see cref="FieldServiceCrossOrganizationSyncApiTests"/>.
/// </summary>
public sealed class FieldWorkContractorDispatchApiTests : IAsyncLifetime, IDisposable
{
    private static readonly Guid Coelba = Guid.Parse("c0e1ba00-0000-4000-8000-000000000641");
    private static readonly Guid Bimbo = Guid.Parse("b1b0b1b0-0000-4000-8000-000000000641");
    private static readonly Guid Topo = Guid.Parse("70b00000-0000-4000-8000-000000000641");
    private const string Dispatcher = "oid-coelba-dispatcher";
    private const string BimboTechnician = "oid-bimbo-technician";
    private const string TopoTechnician = "oid-topo-technician";
    private static readonly DateTime Seeded = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly FakeGrantFeed _grantFeed = new();
    private TestServer _server = null!;

    private sealed class NoOpAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }

    private sealed class FakeGrantFeed : IOrganizationGrantSyncClient
    {
        private readonly List<OrganizationGrantSyncEntry> _entries = [];

        public void Add(OrganizationGrantSyncEntry entry) => _entries.Add(entry with { SequenceNumber = _entries.Count + 1 });

        public Task<IReadOnlyList<OrganizationGrantSyncEntry>> GetSyncBatchAsync(long afterSequence, int take, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OrganizationGrantSyncEntry>>([.. _entries.Where(e => e.SequenceNumber > afterSequence).Take(take)]);
    }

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

        await SeedAsync("fw-bimbo", FieldWorkStatus.Scheduled);
        await SeedAsync("fw-undispatched", FieldWorkStatus.Scheduled);
        await SeedAsync("fw-topo", FieldWorkStatus.Scheduled);
    }

    private void ConfigureServices(IServiceCollection services)
    {
        services.AddRouting();
        HeaderPermissionAuthorization.AddTo(services);
        services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, NoOpAuthenticationHandler>("Test", _ => { });
        services.AddAuthorization(options => options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserAccessor>(sp => new ClaimsPrincipalCurrentUserAccessor(
            () => sp.GetRequiredService<IHttpContextAccessor>().HttpContext?.User,
            new ClaimMapping { ObjectIdClaimTypes = ["oid"], OrganizationIdClaimTypes = ["org_id"] }));
        services.AddScoped<ITenantContext, TokenClaimTenantContext>();

        services.AddOrderTypeRegistry(FieldWorkOrderTypes.RegisterAll);
        services.AddDbContext<ServiceOrderDbContext>(options => options
            .UseSqlite(_connection)
            .ReplaceService<IModelCustomizer, RowVersionDefaultModelCustomizer>());
        services.AddScoped<IServiceOrderRepository>(sp => new ValidatingServiceOrderRepository(
            new EFServiceOrderRepository(sp.GetRequiredService<ServiceOrderDbContext>(), orderTypeRegistry: sp.GetRequiredService<OrderTypeRegistry>()),
            sp.GetRequiredService<OrderTypeRegistry>()));
        services.AddSingleton<IGeoCoreClient>(new FakeGeoCoreClient());
        services.AddSingleton<IOrganizationScopedGeoCoreClient>(new FakeOrganizationScopedGeoCoreClient());
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IFieldWorkTransitionGuard>(NullFieldWorkTransitionGuard.Instance);

        services.AddServiceOrderRules();
        services.AddScoped<IMirroredCrossOrganizationEntitlements, EFMirroredCrossOrganizationEntitlements>();
        services.AddFieldServiceCrossOrganizationAccess();
        services.AddFieldServicePersistence((options, connection) => options.UseSqlite(connection));
    }

    private static void ConfigureApp(IApplicationBuilder app)
    {
        using (var scope = app.ApplicationServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ServiceOrderDbContext>();
            db.Database.EnsureCreated();
            FieldServiceSqliteSchema.Create(scope.ServiceProvider.GetRequiredService<FieldServiceDbContext>());
            db.Database.ExecuteSqlRaw("""
                CREATE TRIGGER ServiceOrders_RowVersion_Update AFTER UPDATE ON ServiceOrders
                BEGIN
                    UPDATE ServiceOrders SET RowVersion = randomblob(8) WHERE rowid = NEW.rowid;
                END;
                """);
        }

        app.Use(async (ctx, next) =>
        {
            var claims = new List<Claim>();
            if (ctx.Request.Headers.TryGetValue("X-Test-Org-Id", out var org)) claims.Add(new Claim("org_id", org.ToString()));
            if (ctx.Request.Headers.TryGetValue("X-Test-Oid", out var oid)) claims.Add(new Claim("oid", oid.ToString()));
            if (claims.Count > 0) ctx.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestScheme"));
            await next();
        });
        app.UseRouting();
        app.UseAuthorization();
        app.UseEndpoints(endpoints =>
        {
            endpoints.MapFieldServiceSyncApi();
            endpoints.MapFieldWorkTransitionApi();
            endpoints.MapFieldWorkContractorDispatchApi();
            endpoints.MapFieldWorkCatalogItemCodesApi();
        });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        _server?.Dispose();
        _connection.Dispose();
    }

    // ── Arrange ──────────────────────────────────────────────────────────────

    private async Task SeedAsync(string id, string status)
    {
        using var scope = _server.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>().AddAsync(new ServiceOrder
        {
            Id = id,
            Title = id,
            OrderTypeId = FieldWorkOrderTypes.FieldWorkId,
            CreatedBy = "seed",
            Status = status,
            OrganizationId = Coelba,
            CreatedAt = Seeded,
        });
    }

    /// <summary>COELBA's grant to a contractor: field-work orders under <paramref name="scopeId"/> (none = all of them).</summary>
    private static OrganizationGrantSyncEntry CoelbaGrant(Guid contractor, string? scopeId, string? orderTypeId = null) => new()
    {
        SequenceNumber = 0,
        GrantId = Guid.NewGuid(),
        GranteeOrganizationId = contractor,
        ResourceOrganizationId = Coelba,
        ResourceType = "ServiceOrder",
        ScopeId = scopeId,
        IsActive = true,
        AllowedActions = ["serviceorders:view", "serviceorders:accept", "serviceorders:execute", "serviceorders:complete"],
        RequiresScopedRole = false,
        OrderTypeIds = [orderTypeId ?? FieldWorkOrderTypes.FieldWorkId],
    };

    private async Task GrantAsync(params OrganizationGrantSyncEntry[] grants)
    {
        foreach (var grant in grants) _grantFeed.Add(grant);
        var scopes = _server.Services.GetRequiredService<IServiceScopeFactory>();
        using var worker = new OrganizationGrantSyncWorker(
            scopes, _grantFeed, TimeProvider.System, Options.Create(new OrganizationGrantSyncOptions()), NullLogger<OrganizationGrantSyncWorker>.Instance);
        await worker.SyncNextBatchAsync();
    }

    private Task GrantBothContractorsAsync() => GrantAsync(CoelbaGrant(Bimbo, "bimbo"), CoelbaGrant(Topo, "topo"));

    // ── Act ──────────────────────────────────────────────────────────────────

    private sealed record DispatchBody(Guid ContractorOrganizationId, string TechnicianUserId, byte[] RowVersion);

    private sealed record TransitionBody(string NewStatus, byte[] RowVersion);

    private HttpClient Client(Guid organization, string oid)
    {
        var client = _server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Org-Id", organization.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Oid", oid);
        return client;
    }

    private static Uri DispatchUri(string id) => new($"/api/field-service/orders/{id}/contractor-dispatch", UriKind.Relative);

    private static Uri TransitionUri(string id) => new($"/api/field-service/orders/{id}/field-work-transition", UriKind.Relative);

    private static readonly Uri PullAll =
        new($"/api/field-service/sync/service-orders?sinceUtc={Uri.EscapeDataString(DateTime.MinValue.ToString("O"))}", UriKind.Relative);

    private async Task<ServiceOrder> StoredAsync(string id)
    {
        using var scope = _server.Services.CreateScope();
        return (ServiceOrder)(await scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>().GetByIdAsync(id))!;
    }

    private async Task<HttpResponseMessage> DispatchAsync(string id, Guid contractor, string technician, Guid? asOrganization = null)
    {
        using var client = Client(asOrganization ?? Coelba, Dispatcher);
        return await client.PostAsJsonAsync(DispatchUri(id), new DispatchBody(contractor, technician, (await StoredAsync(id)).RowVersion));
    }

    private async Task<List<string>> PullIdsAsync(Guid organization, string oid)
    {
        using var client = Client(organization, oid);
        var response = await client.GetAsync(PullAll);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return [.. (await response.Content.ReadFromJsonAsync<List<ServiceOrder>>())!.Select(o => o.Id)];
    }

    private async Task<HttpResponseMessage> TransitionAsync(Guid organization, string oid, string id, string newStatus)
    {
        using var client = Client(organization, oid);
        return await client.PostAsJsonAsync(TransitionUri(id), new TransitionBody(newStatus, (await StoredAsync(id)).RowVersion));
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.GetProperty("code").GetString();
    }

    // ── Dispatch ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Dispatch_StampsTheGrantsScope_TheContractorAndTheTechnician_MovesToDispatched_AndLogsIt()
    {
        await GrantBothContractorsAsync();

        var response = await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var order = await StoredAsync("fw-bimbo");
        order.Status.Should().Be(FieldWorkStatus.Dispatched);
        order.AssignedTo.Should().Be(BimboTechnician);
        order.Attributes.Should().Contain(FieldWorkContractorDispatchRestApiExtensions.ScopeIdAttribute, "bimbo");
        order.Attributes.Should().Contain(ServiceOrderBoqAttributes.ContractorOrganizationIdKey, Bimbo.ToString());
        order.ActionLog.Should().ContainSingle().Which.Should().Match<OrderActionLog>(e =>
            e.Action == OrderAction.Dispatch && e.PerformedBy == Dispatcher && e.ResultingStatus == FieldWorkStatus.Dispatched);
        order.Dispatches.Should().BeEmpty("access comes from the grant alone, never from a dispatch-recipient record");
    }

    [Fact]
    public async Task Dispatch_ToAContractorWithoutAGrant_IsRefused_AndChangesNothing()
    {
        var response = await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ProblemCodeAsync(response)).Should().Be(FieldWorkContractorDispatchRestApiExtensions.ContractorNotGrantedCode);
        var order = await StoredAsync("fw-bimbo");
        order.Status.Should().Be(FieldWorkStatus.Scheduled);
        order.ActionLog.Should().BeEmpty();
    }

    [Fact]
    public async Task Dispatch_UnderAGrantForAnotherOrderType_IsRefused()
    {
        await GrantAsync(CoelbaGrant(Bimbo, "bimbo", orderTypeId: "inspection"));

        var response = await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ProblemCodeAsync(response)).Should().Be(FieldWorkContractorDispatchRestApiExtensions.ContractorNotGrantedCode);
    }

    [Fact]
    public async Task Dispatch_UnderGrantsOfTwoScopes_IsRefusedAsAmbiguous()
    {
        await GrantAsync(CoelbaGrant(Bimbo, "bimbo-north"), CoelbaGrant(Bimbo, "bimbo-south"));

        var response = await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ProblemCodeAsync(response)).Should().Be(FieldWorkContractorDispatchRestApiExtensions.ContractorGrantAmbiguousCode);
    }

    [Fact]
    public async Task Dispatch_ByAnotherOrganization_IsNotFound()
    {
        await GrantBothContractorsAsync();

        var response = await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician, asOrganization: Bimbo);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("own")]
    [InlineData("empty")]
    [InlineData("no-technician")]
    public async Task Dispatch_WithoutAContractorOrTechnician_IsABadRequest(string defect)
    {
        await GrantBothContractorsAsync();
        var (contractor, technician) = defect switch
        {
            "own" => (Coelba, BimboTechnician),
            "empty" => (Guid.Empty, BimboTechnician),
            _ => (Bimbo, " "),
        };

        var response = await DispatchAsync("fw-bimbo", contractor, technician);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Dispatch_OfAnOrderNotYetScheduled_IsABadRequest()
    {
        await GrantBothContractorsAsync();
        await TransitionAsync(Coelba, Dispatcher, "fw-bimbo", FieldWorkStatus.Dispatched);
        await TransitionAsync(Coelba, Dispatcher, "fw-bimbo", FieldWorkStatus.EnRoute);

        var response = await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ── The contractor's technician ──────────────────────────────────────────

    [Fact]
    public async Task TheContractorsTechnician_PullsTheDispatchedOrder_AndNoneOfTheDistributorsOthers()
    {
        await GrantBothContractorsAsync();
        (await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DispatchAsync("fw-topo", Topo, TopoTechnician)).StatusCode.Should().Be(HttpStatusCode.OK);

        var bimbo = await PullIdsAsync(Bimbo, BimboTechnician);
        var topo = await PullIdsAsync(Topo, TopoTechnician);

        bimbo.Should().Equal("fw-bimbo");
        topo.Should().Equal("fw-topo");
    }

    [Fact]
    public async Task TheContractorsTechnician_TransitionsTheDispatchedOrder()
    {
        await GrantBothContractorsAsync();
        (await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician)).StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await TransitionAsync(Bimbo, BimboTechnician, "fw-bimbo", FieldWorkStatus.EnRoute);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var order = await StoredAsync("fw-bimbo");
        order.Status.Should().Be(FieldWorkStatus.EnRoute);
        order.OrganizationId.Should().Be(Coelba, "the order stays the distributor's");
        order.ActionLog.Should().Contain(e => e.PerformedBy == BimboTechnician && e.ResultingStatus == FieldWorkStatus.EnRoute);
    }

    [Theory]
    [InlineData("fw-undispatched")]
    [InlineData("fw-topo")]
    public async Task TheContractorsTechnician_CannotTransitionTheDistributorsOtherOrders(string orderId)
    {
        await GrantBothContractorsAsync();
        (await DispatchAsync("fw-topo", Topo, TopoTechnician)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician)).StatusCode.Should().Be(HttpStatusCode.OK);
        var before = (await StoredAsync(orderId)).Status;

        var response = await TransitionAsync(Bimbo, BimboTechnician, orderId, FieldWorkStatus.EnRoute);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StoredAsync(orderId)).Status.Should().Be(before);
    }

    [Fact]
    public async Task AnotherContractorsTechnician_CannotTransitionTheDispatchedOrder()
    {
        await GrantBothContractorsAsync();
        (await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician)).StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await TransitionAsync(Topo, TopoTechnician, "fw-bimbo", FieldWorkStatus.EnRoute);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StoredAsync("fw-bimbo")).Status.Should().Be(FieldWorkStatus.Dispatched);
    }

    [Fact]
    public async Task ADispatchedOrder_ReDispatchedToAnotherContractor_LeavesTheFirstOnesReach()
    {
        await GrantBothContractorsAsync();
        (await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await DispatchAsync("fw-bimbo", Topo, TopoTechnician)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await PullIdsAsync(Bimbo, BimboTechnician)).Should().BeEmpty();
        (await PullIdsAsync(Topo, TopoTechnician)).Should().Equal("fw-bimbo");
        (await StoredAsync("fw-bimbo")).AssignedTo.Should().Be(TopoTechnician);
    }

    [Fact]
    public async Task Dispatch_WithoutTheAssignPermission_Is403_AndChangesNothing()
    {
        await GrantBothContractorsAsync();
        using var client = Client(Coelba, Dispatcher);
        client.DefaultRequestHeaders.Add(HeaderPermissionAuthorization.Header, "serviceorders:view,serviceorders:approve");

        var response = await client.PostAsJsonAsync(DispatchUri("fw-bimbo"), new DispatchBody(Bimbo, BimboTechnician, (await StoredAsync("fw-bimbo")).RowVersion));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "XD01-655");
        (await StoredAsync("fw-bimbo")).Status.Should().NotBe(FieldWorkStatus.Dispatched);
    }

    // ── The order's US catalog codes (XD01-674) ──────────────────────────────

    private sealed record BoqBody(string NewStatus, byte[] RowVersion, Dictionary<string, string> Attributes);

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static Uri CatalogCodesUri(string id, string query = "") =>
        new($"/api/field-service/orders/{id}/us-catalog-items{query}", UriKind.Relative);

    /// <summary>
    /// COELBA's catalog: US-EL-014 in two versions (the current one's description wins), US-EL-020, and US-FUTURO not yet in
    /// effect; BIMBO's own catalog holds US-BIMBO-1.
    /// </summary>
    private async Task SeedCatalogAsync()
    {
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        using var scope = _server.Services.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IUsCatalogRepository>();
        await catalog.AddAsync(CatalogItem(Coelba, "US-EL-014", "Troca de poste (antiga)", now.AddYears(-2), now.AddYears(-1)));
        await catalog.AddAsync(CatalogItem(Coelba, "US-EL-014", "Troca de poste", now.AddYears(-1), null));
        await catalog.AddAsync(CatalogItem(Coelba, "US-EL-020", "Lançamento de cabo", now.AddYears(-1), null));
        await catalog.AddAsync(CatalogItem(Coelba, "US-FUTURO", "Ainda não vigente", now.AddDays(30), null));
        await catalog.AddAsync(CatalogItem(Bimbo, "US-BIMBO-1", "Catálogo da contratada", now.AddYears(-1), null));
        await catalog.SaveChangesAsync();
    }

    private static UsCatalogItem CatalogItem(Guid organization, string code, string description, DateTime from, DateTime? to) => new()
    {
        OrganizationId = organization,
        ItemCode = code,
        Description = description,
        Unit = "un",
        BaseUsFactor = 2.5m,
        RegionalMultiplier = 1.2m,
        MonetaryConversionRate = 85m,
        EffectiveFrom = from,
        EffectiveTo = to,
    };

    /// <summary>The dispatched order, as its technician would have it once on site and working (the arrival's geofence is not this suite's).</summary>
    private async Task MoveToInProgressAsync(string id)
    {
        using var scope = _server.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ServiceOrderDbContext>();
        await db.Database.ExecuteSqlAsync($"UPDATE ServiceOrders SET Status = {FieldWorkStatus.InProgress} WHERE Id = {id}");
    }

    private async Task<HttpResponseMessage> RecordBoqAsync(Guid organization, string oid, string id, string lines)
    {
        using var client = Client(organization, oid);
        return await client.PostAsJsonAsync(TransitionUri(id), new BoqBody(
            FieldWorkStatus.InProgress, (await StoredAsync(id)).RowVersion,
            new Dictionary<string, string>(StringComparer.Ordinal) { [ServiceOrderBoqAttributes.BoqLinesKey] = lines }));
    }

    [Fact]
    public async Task TheContractorsTechnician_ReadsTheOrdersCatalogCodesInEffect_WithoutUnitsOrRates()
    {
        await GrantBothContractorsAsync();
        await SeedCatalogAsync();
        (await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician)).StatusCode.Should().Be(HttpStatusCode.OK);

        using var client = Client(Bimbo, BimboTechnician);
        var response = await client.GetAsync(CatalogCodesUri("fw-bimbo"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        var page = JsonSerializer.Deserialize<PagedResult<UsCatalogItemCode>>(body, WebJson)!;
        page.TotalCount.Should().Be(2);
        page.Items.Should().Equal(new UsCatalogItemCode("US-EL-014", "Troca de poste"), new UsCatalogItemCode("US-EL-020", "Lançamento de cabo"));
        body.Should().NotContainAny("unit", "Factor", "Multiplier", "Rate", "effective");
    }

    [Fact]
    public async Task TheCatalogCodes_ArePagedByCode_AndNarrowedByAPrefix()
    {
        await SeedCatalogAsync();
        using var client = Client(Coelba, Dispatcher);

        var second = await client.GetFromJsonAsync<PagedResult<UsCatalogItemCode>>(CatalogCodesUri("fw-undispatched", "?page=2&pageSize=1"));
        var narrowed = await client.GetFromJsonAsync<PagedResult<UsCatalogItemCode>>(CatalogCodesUri("fw-undispatched", "?itemCode=US-EL-01"));

        second!.TotalCount.Should().Be(2);
        second.Items.Select(c => c.ItemCode).Should().Equal("US-EL-020");
        narrowed!.TotalCount.Should().Be(1);
        narrowed.Items.Select(c => c.ItemCode).Should().Equal("US-EL-014");
    }

    [Theory]
    [InlineData("?page=0")]
    [InlineData("?pageSize=0")]
    [InlineData("?pageSize=101")]
    public async Task TheCatalogCodes_OutsideThePageBounds_AreABadRequest(string query)
    {
        using var client = Client(Coelba, Dispatcher);

        (await client.GetAsync(CatalogCodesUri("fw-undispatched", query))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("fw-undispatched")]
    [InlineData("fw-topo")]
    [InlineData("no-such-order")]
    public async Task TheCatalogCodes_OfAnOrderTheCallerCannotWork_AreNotFound(string orderId)
    {
        await GrantBothContractorsAsync();
        await SeedCatalogAsync();
        (await DispatchAsync("fw-topo", Topo, TopoTechnician)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician)).StatusCode.Should().Be(HttpStatusCode.OK);

        using var client = Client(Bimbo, BimboTechnician);

        (await client.GetAsync(CatalogCodesUri(orderId))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("US-BIMBO-1", "the contractor's own catalog is not the order's")]
    [InlineData("US-FUTURO", "a code not yet in effect")]
    [InlineData("US-NOPE", "a code in no catalog")]
    public async Task TheContractorsTechnician_RecordingACodeNotInTheOrdersCatalog_IsRefusedNamingIt(string code, string because)
    {
        await GrantBothContractorsAsync();
        await SeedCatalogAsync();
        (await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician)).StatusCode.Should().Be(HttpStatusCode.OK);
        await MoveToInProgressAsync("fw-bimbo");

        var response = await RecordBoqAsync(Bimbo, BimboTechnician, "fw-bimbo", $$"""[{"itemCode":"US-EL-014","quantity":1},{"itemCode":"{{code}}","quantity":1}]""");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, because);
        (await response.Content.ReadAsStringAsync()).Should().Contain(code).And.NotContain("US-EL-014");
        (await StoredAsync("fw-bimbo")).Attributes.Should().NotContainKey(ServiceOrderBoqAttributes.BoqLinesKey);
    }

    [Fact]
    public async Task TheContractorsTechnician_RecordsBoqLines_WithTheOrdersCatalogCodes()
    {
        await GrantBothContractorsAsync();
        await SeedCatalogAsync();
        (await DispatchAsync("fw-bimbo", Bimbo, BimboTechnician)).StatusCode.Should().Be(HttpStatusCode.OK);
        await MoveToInProgressAsync("fw-bimbo");
        const string lines = """[{"itemCode":"US-EL-014","quantity":1},{"itemCode":"US-EL-020","quantity":2.5}]""";

        var response = await RecordBoqAsync(Bimbo, BimboTechnician, "fw-bimbo", lines);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await StoredAsync("fw-bimbo")).Attributes.Should().Contain(ServiceOrderBoqAttributes.BoqLinesKey, lines);
    }
}
