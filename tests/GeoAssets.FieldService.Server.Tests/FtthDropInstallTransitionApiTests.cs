using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Services.Evidence;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.FieldService.Persistence;
using GeoAssets.FieldService.Server;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Infrastructure.Observability;
using GeoAssets.NeutralOperator.Application.Bss;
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
/// The FTTH drop-install transition route over a real (SQLite) order store — its XD01-280 behaviour (graph, OPM guard,
/// activation webhook, own organization or 404) and XD01-653's offline contract: attributes merged before the guards,
/// the caller's RowVersion, the idempotency key, attribute-only actions, the action log, a contractor's grant, and
/// Activated refused until all four evidence slots are uploaded through the photo route. XD01-654: a failed-budget action
/// asking for an upstream CTO repair spawns its repair order once.
/// </summary>
public sealed class FtthDropInstallTransitionApiTests : IAsyncLifetime, IDisposable
{
    private static readonly Guid Isp = Guid.Parse("15b00000-0000-4000-8000-000000000653");
    private static readonly Guid Contractor = Guid.Parse("c0c0c0c0-0000-4000-8000-000000000653");
    private const string Technician = "oid-technician";
    private const string ContractorTechnician = "oid-contractor-technician";
    private const string SigningKey = "test-field-work-evidence-signing-key-0653";
    private const string Prefix = "/api/field-service/isp/ftth-drop-install";
    private static readonly DateTime Seeded = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly FakeGrantFeed _grantFeed = new();
    private readonly FakeWebhookDispatcher _webhooks = new();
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

    private sealed class FakeWebhookDispatcher : IBssOssOutboundWebhookDispatcher
    {
        public List<string> Providers { get; } = [];

        public Task DispatchAsync(string providerId, string payloadJson, CancellationToken ct = default)
        {
            Providers.Add(providerId);
            return Task.CompletedTask;
        }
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
        services.AddScoped<IServiceOrderRepository>(sp => new ValidatingServiceOrderRepository(
            new EFServiceOrderRepository(sp.GetRequiredService<ServiceOrderDbContext>(), orderTypeRegistry: sp.GetRequiredService<OrderTypeRegistry>()),
            sp.GetRequiredService<OrderTypeRegistry>()));
        services.AddFieldServicePersistence((options, connection) => options.UseSqlite(connection));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new BssOssOrderAdapterRegistry([new IxcSoftOrderAdapter()]));
        services.AddSingleton<IBssOssOutboundWebhookDispatcher>(_webhooks);
        services.AddScoped<FtthDropInstallActivationDispatchService>();
        services.AddSingleton(new GeoAssetsMeter("test"));
        services.AddSingleton(Options.Create(new FieldWorkEvidenceOptions { SigningKey = SigningKey }));

        services.AddServiceOrderRules();
        services.AddScoped<IMirroredCrossOrganizationEntitlements, EFMirroredCrossOrganizationEntitlements>();
        services.AddFieldServiceCrossOrganizationAccess();
    }

    private static void ConfigureApp(IApplicationBuilder app)
    {
        using (var scope = app.ApplicationServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ServiceOrderDbContext>();
            db.Database.EnsureCreated();
            db.Database.ExecuteSqlRaw("""
                CREATE TRIGGER ServiceOrders_RowVersion_Update AFTER UPDATE ON ServiceOrders
                BEGIN
                    UPDATE ServiceOrders SET RowVersion = randomblob(8) WHERE rowid = NEW.rowid;
                END;
                """);
            FieldServiceSqliteSchema.Create(scope.ServiceProvider.GetRequiredService<FieldServiceDbContext>());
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
            endpoints.MapFtthDropInstallApi();
            endpoints.MapFieldWorkPhotoApi();
        });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        _server?.Dispose();
        _connection.Dispose();
    }

    // ── Arrange ──────────────────────────────────────────────────────────────

    private async Task SeedAsync(string id, string status, Dictionary<string, string>? attributes = null, string orderTypeId = FtthDropInstallOrderTypes.FtthDropInstallId)
    {
        using var scope = _server.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>().AddAsync(new ServiceOrder
        {
            Id = id,
            Title = id,
            OrderTypeId = orderTypeId,
            CreatedBy = "seed",
            Status = status,
            OrganizationId = Isp,
            CreatedAt = Seeded,
            Attributes = attributes ?? [],
        });
    }

    private static Dictionary<string, string> IxcAttributes() => new(StringComparer.Ordinal)
    {
        [BssOrderAttributes.ProviderIdKey] = "IXC",
        [BssOrderAttributes.SubscriberIdKey] = "cli-1",
        [FtthDropInstallChecklistAttributes.OntFsanKey] = "FSAN123",
        [FtthDropInstallChecklistAttributes.OntMacAddressKey] = "AA:BB:CC:DD:EE:FF",
    };

    private async Task<ServiceOrder> ReadAsync(string id)
    {
        using var scope = _server.Services.CreateScope();
        return (ServiceOrder)(await scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>().GetByIdAsync(id))!;
    }

    private async Task<IReadOnlyList<OrderActionLog>> ActionsOfAsync(string id)
    {
        using var scope = _server.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>().GetByIdAsync(id))!.ActionLog;
    }

    private HttpClient Client(Guid organization, string oid = Technician)
    {
        var client = _server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Org-Id", organization.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Oid", oid);
        return client;
    }

    private sealed record Request(string NewStatus, byte[]? RowVersion = null, Dictionary<string, string>? Attributes = null, string? IdempotencyKey = null);

    private sealed record Answer(string OrderId, string Status, bool ActivationWebhookDispatched, byte[] RowVersion, bool Duplicate, string? UpstreamCtoRepairOrderId);

    private static Task<HttpResponseMessage> TransitionAsync(HttpClient client, string id, Request request) =>
        client.PostAsJsonAsync(new Uri($"{Prefix}/{id}/transition", UriKind.Relative), request);

    private static byte[] SignedPhoto(string orderId, byte marker)
    {
        byte[] raw = [0xFF, 0xD8, 0xFF, 0xDB, marker, 0x02, 0xFF, 0xD9];
        var capturedAt = new DateTimeOffset(2026, 12, 11, 14, 0, 0, TimeSpan.Zero);
        var key = FieldWorkEvidenceKeys.Derive(SigningKey, Isp, orderId);
        var signature = EvidenceHmacSigner.ComputeSignature(raw, -12.97, -38.5, capturedAt, orderId, key);
        var descriptor = new EvidenceSignatureDescriptor(signature, -12.97, -38.5, capturedAt, orderId);
        return JpegExifImageDescriptionCodec.WriteImageDescription(raw, descriptor.ToDescriptorString());
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, string orderId, string query, byte marker)
    {
        var content = new ByteArrayContent(SignedPhoto(orderId, marker));
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return client.PostAsync(new Uri($"/api/field-service/orders/{orderId}/photos?{query}", UriKind.Relative), content);
    }

    // ── XD01-280 behaviour, kept ─────────────────────────────────────────────

    [Fact]
    public async Task AnUnguardedEdge_IsApplied_WithItsActionLogged_AndNoWebhook()
    {
        await SeedAsync("ftth-1", FtthDropInstallStatus.CrmSale);
        using var client = Client(Isp);

        var response = await TransitionAsync(client, "ftth-1", new Request(FtthDropInstallStatus.CtoPortTest));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var answer = (await response.Content.ReadFromJsonAsync<Answer>())!;
        answer.Status.Should().Be(FtthDropInstallStatus.CtoPortTest);
        answer.RowVersion.Should().Equal((await ReadAsync("ftth-1")).RowVersion);
        (await ActionsOfAsync("ftth-1")).Should().ContainSingle()
            .Which.Should().Match<OrderActionLog>(e => e.PerformedBy == Technician && e.ResultingStatus == FtthDropInstallStatus.CtoPortTest);
        _webhooks.Providers.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnknownOrder_OrAnotherOrganizations_Is404()
    {
        await SeedAsync("ftth-1", FtthDropInstallStatus.CrmSale);
        using var outsider = Client(Contractor, ContractorTechnician);
        using var client = Client(Isp);

        (await TransitionAsync(client, "missing", new Request(FtthDropInstallStatus.CtoPortTest))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await TransitionAsync(outsider, "ftth-1", new Request(FtthDropInstallStatus.CtoPortTest))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task WithoutAPrincipal_Is401()
    {
        using var client = _server.CreateClient();

        (await TransitionAsync(client, "ftth-1", new Request(FtthDropInstallStatus.CtoPortTest))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AnEdgeTheGraphLacks_Is400()
    {
        await SeedAsync("ftth-1", FtthDropInstallStatus.CrmSale);
        using var client = Client(Isp);

        (await TransitionAsync(client, "ftth-1", new Request(FtthDropInstallStatus.Activated))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ── XD01-653: the offline contract ───────────────────────────────────────

    [Fact]
    public async Task TheStepsAttributes_AreMergedBeforeTheOpmGuardLooks()
    {
        await SeedAsync("ftth-1", FtthDropInstallStatus.TagAffixed);
        using var client = Client(Isp);

        var withoutReading = await TransitionAsync(client, "ftth-1", new Request(FtthDropInstallStatus.PtoPower));
        var withReading = await TransitionAsync(client, "ftth-1", new Request(FtthDropInstallStatus.PtoPower, Attributes: new(StringComparer.Ordinal)
        {
            [FtthDropInstallChecklistAttributes.PtoReadingDbmKey] = "-21.5",
            [FtthDropInstallTransitioner.OpmReadingPassedAttributeKey] = "true",
        }));

        withoutReading.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        withReading.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadAsync("ftth-1")).Attributes.Should().Contain(FtthDropInstallChecklistAttributes.PtoReadingDbmKey, "-21.5");
    }

    [Fact]
    public async Task AFailedReading_IsRecordedWithoutMovingTheOrder()
    {
        await SeedAsync("ftth-1", FtthDropInstallStatus.TagAffixed);
        using var client = Client(Isp);

        var response = await TransitionAsync(client, "ftth-1", new Request(FtthDropInstallStatus.TagAffixed, Attributes: new(StringComparer.Ordinal)
        {
            [FtthDropInstallTransitioner.OpmReadingPassedAttributeKey] = "false",
            ["upstreamCtoRepairRequested"] = "true",
        }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var order = await ReadAsync("ftth-1");
        order.Status.Should().Be(FtthDropInstallStatus.TagAffixed);
        order.Attributes.Should().Contain("upstreamCtoRepairRequested", "true");
    }

    [Fact]
    public async Task AStaleRowVersion_Is409()
    {
        await SeedAsync("ftth-1", FtthDropInstallStatus.CrmSale);
        using var client = Client(Isp);
        var stale = (await ReadAsync("ftth-1")).RowVersion;
        await TransitionAsync(client, "ftth-1", new Request(FtthDropInstallStatus.CtoPortTest, stale));

        var response = await TransitionAsync(client, "ftth-1", new Request(FtthDropInstallStatus.DropLaunch, stale));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task TheLastActionReplayed_IsADuplicate_AndChangesNothing()
    {
        await SeedAsync("ftth-1", FtthDropInstallStatus.CrmSale);
        using var client = Client(Isp);
        var request = new Request(FtthDropInstallStatus.CtoPortTest, (await ReadAsync("ftth-1")).RowVersion, IdempotencyKey: "action-1");
        await TransitionAsync(client, "ftth-1", request);
        var applied = await ReadAsync("ftth-1");

        var again = await TransitionAsync(client, "ftth-1", request);

        again.StatusCode.Should().Be(HttpStatusCode.OK);
        (await again.Content.ReadFromJsonAsync<Answer>())!.Duplicate.Should().BeTrue();
        (await ReadAsync("ftth-1")).RowVersion.Should().Equal(applied.RowVersion);
        (await ActionsOfAsync("ftth-1")).Should().ContainSingle();
    }

    [Fact]
    public async Task AContractorsTechnician_UnderItsGrant_WorksTheOrder()
    {
        await SeedAsync("ftth-1", FtthDropInstallStatus.CrmSale);
        await GrantContractorAsync();
        using var technician = Client(Contractor, ContractorTechnician);

        var response = await TransitionAsync(technician, "ftth-1", new Request(FtthDropInstallStatus.CtoPortTest));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── XD01-653: Activated needs every evidence photo, uploaded ─────────────

    [Fact]
    public async Task Activated_IsRefusedUntilAllFourSlotsAreUploaded_ThenDispatchesTheWebhook()
    {
        await SeedAsync("ftth-1", FtthDropInstallStatus.OntProvisioned, IxcAttributes());
        using var client = Client(Isp);

        var claimedOnly = await TransitionAsync(client, "ftth-1", new Request(FtthDropInstallStatus.Activated, Attributes: new(StringComparer.Ordinal)
        {
            [ServiceOrderFtthEvidenceAttributes.CapturedSlotsKey] = """["CtoConnection","DropAnchorTag","PtoAndOnt","CustomerSignOnGlass"]""",
        }));
        byte marker = 1;
        foreach (var slot in Enum.GetNames<FtthEvidenceSlot>())
            (await UploadAsync(client, "ftth-1", $"slot={slot}", marker++)).StatusCode.Should().Be(HttpStatusCode.Created);
        var activated = await TransitionAsync(client, "ftth-1", new Request(FtthDropInstallStatus.Activated));

        claimedOnly.StatusCode.Should().Be(HttpStatusCode.BadRequest, "slots a request merely names are not photos the server holds");
        activated.StatusCode.Should().Be(HttpStatusCode.OK);
        (await activated.Content.ReadFromJsonAsync<Answer>())!.ActivationWebhookDispatched.Should().BeTrue();
        _webhooks.Providers.Should().Equal("IXC");
        ServiceOrderFtthEvidenceAttributes.ReadCapturedSlots((await ReadAsync("ftth-1")).Attributes)
            .Should().BeEquivalentTo(Enum.GetValues<FtthEvidenceSlot>());
    }

    [Fact]
    public async Task ThePhotoRoute_TakesSlotsForAFtthOrderOnly_AndStagesForTheOthers()
    {
        await SeedAsync("ftth-1", FtthDropInstallStatus.OntProvisioned);
        await SeedAsync("fw-1", FieldWorkStatus.InProgress, orderTypeId: FieldWorkOrderTypes.FieldWorkId);
        using var client = Client(Isp);

        (await UploadAsync(client, "ftth-1", "stage=Before&itemCode=US-EL-014", 1)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await UploadAsync(client, "fw-1", "slot=PtoAndOnt", 2)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await UploadAsync(client, "ftth-1", "slot=Sideways", 3)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await UploadAsync(client, "ftth-1", "slot=PtoAndOnt&stage=Before", 4)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await UploadAsync(client, "ftth-1", "slot=ptoandont", 5)).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    // ── XD01-654: the upstream CTO repair order ──────────────────────────────

    private static Dictionary<string, string> AtTheCto(string ctoReading) => new(StringComparer.Ordinal)
    {
        [FtthDropInstallChecklistAttributes.CtoFeatureIdKey] = "cto-7",
        [FtthDropInstallChecklistAttributes.CtoReadingDbmKey] = ctoReading,
    };

    private static Dictionary<string, string> FailedReading(string ptoReading) => new(StringComparer.Ordinal)
    {
        [FtthDropInstallChecklistAttributes.PtoReadingDbmKey] = ptoReading,
        [FtthDropInstallTransitioner.OpmReadingPassedAttributeKey] = "false",
        [FtthDropInstallChecklistAttributes.UpstreamCtoRepairRequestedKey] = "true",
    };

    [Fact]
    public async Task AFailedBudgetAction_SpawnsExactlyOneRepairOrder_ReplayedOrRepeated()
    {
        await SeedAsync("ftth-1", FtthDropInstallStatus.TagAffixed, AtTheCto("-23.5"));
        using var client = Client(Isp);
        var failed = new Request(FtthDropInstallStatus.TagAffixed, (await ReadAsync("ftth-1")).RowVersion, FailedReading("-24"), "action-1");

        var first = (await (await TransitionAsync(client, "ftth-1", failed)).Content.ReadFromJsonAsync<Answer>())!;
        var replayed = (await (await TransitionAsync(client, "ftth-1", failed)).Content.ReadFromJsonAsync<Answer>())!;
        var repeated = await TransitionAsync(client, "ftth-1",
            new Request(FtthDropInstallStatus.TagAffixed, first.RowVersion, FailedReading("-24.5"), "action-2"));

        var repairId = first.UpstreamCtoRepairOrderId;
        repairId.Should().NotBeNullOrEmpty();
        replayed.Duplicate.Should().BeTrue();
        repeated.StatusCode.Should().Be(HttpStatusCode.OK);
        (await repeated.Content.ReadFromJsonAsync<Answer>())!.UpstreamCtoRepairOrderId.Should().BeNull();

        var drop = await ReadAsync("ftth-1");
        drop.Status.Should().Be(FtthDropInstallStatus.TagAffixed);
        drop.ChildOrderIds.Should().Equal(repairId);
        drop.Attributes.Should().Contain(FtthDropInstallChecklistAttributes.UpstreamCtoRepairOrderIdKey, repairId!);
        (await ActionsOfAsync("ftth-1")).Should().HaveCount(2)
            .And.ContainSingle(e => e.Comment != null && e.Comment.Contains(repairId!, StringComparison.Ordinal));

        var repair = await ReadAsync(repairId!);
        repair.OrderTypeId.Should().Be(CtoRepairOrderTypes.CtoRepairId);
        repair.ParentOrderId.Should().Be("ftth-1");
        repair.OrganizationId.Should().Be(Isp);
        repair.Status.Should().Be(FieldWorkStatus.Draft);
        repair.Attributes.Should().Contain("ctoFeatureId", "cto-7")
            .And.Contain(FtthDropInstallChecklistAttributes.CtoReadingDbmKey, "-23.5")
            .And.Contain(FtthDropInstallChecklistAttributes.PtoReadingDbmKey, "-24");
    }

    [Fact]
    public async Task APassingReading_OrALocalFailureOfTheDrop_SpawnsNoRepairOrder()
    {
        await SeedAsync("ftth-pass", FtthDropInstallStatus.TagAffixed, AtTheCto("-18"));
        await SeedAsync("ftth-pto", FtthDropInstallStatus.TagAffixed, AtTheCto("-18"));
        using var client = Client(Isp);

        var passing = await TransitionAsync(client, "ftth-pass", new Request(FtthDropInstallStatus.PtoPower, Attributes: new(StringComparer.Ordinal)
        {
            [FtthDropInstallChecklistAttributes.PtoReadingDbmKey] = "-18.2",
            [FtthDropInstallTransitioner.OpmReadingPassedAttributeKey] = "true",
        }));
        var ptoOnly = await TransitionAsync(client, "ftth-pto", new Request(FtthDropInstallStatus.TagAffixed, Attributes: FailedReading("-26")));

        passing.StatusCode.Should().Be(HttpStatusCode.OK);
        ptoOnly.StatusCode.Should().Be(HttpStatusCode.OK);
        (await passing.Content.ReadFromJsonAsync<Answer>())!.UpstreamCtoRepairOrderId.Should().BeNull();
        (await ptoOnly.Content.ReadFromJsonAsync<Answer>())!.UpstreamCtoRepairOrderId.Should().BeNull();
        (await ReadAsync("ftth-pass")).ChildOrderIds.Should().BeEmpty();
        (await ReadAsync("ftth-pto")).ChildOrderIds.Should().BeEmpty();
    }

    [Fact]
    public async Task AContractorsFailedReading_SpawnsTheRepairOrderInTheDropsOrganization()
    {
        await SeedAsync("ftth-1", FtthDropInstallStatus.TagAffixed, AtTheCto("-23.5"));
        await GrantContractorAsync();
        using var technician = Client(Contractor, ContractorTechnician);

        var response = await TransitionAsync(technician, "ftth-1", new Request(FtthDropInstallStatus.TagAffixed, Attributes: FailedReading("-24")));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var repairId = (await response.Content.ReadFromJsonAsync<Answer>())!.UpstreamCtoRepairOrderId;
        (await ReadAsync(repairId!)).OrganizationId.Should().Be(Isp);
    }

    private async Task GrantContractorAsync()
    {
        _grantFeed.Add(new OrganizationGrantSyncEntry
        {
            SequenceNumber = 0,
            GrantId = Guid.NewGuid(),
            GranteeOrganizationId = Contractor,
            ResourceOrganizationId = Isp,
            ResourceType = "ServiceOrder",
            IsActive = true,
            AllowedActions = ["serviceorders:view", "serviceorders:execute", "serviceorders:complete"],
            RequiresScopedRole = false,
            OrderTypeIds = [FtthDropInstallOrderTypes.FtthDropInstallId],
        });
        using var worker = new OrganizationGrantSyncWorker(
            _server.Services.GetRequiredService<IServiceScopeFactory>(), _grantFeed, TimeProvider.System,
            Options.Create(new OrganizationGrantSyncOptions()), NullLogger<OrganizationGrantSyncWorker>.Instance);
        await worker.SyncNextBatchAsync();
    }
}
