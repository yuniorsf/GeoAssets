using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Services.Evidence;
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
/// XD01-652 over the real routes: <c>POST orders/{id}/photos</c> stores a photo signed with the order's evidence key
/// (<c>GET orders/{id}/evidence-key</c>), names it in the order's <c>photoEvidenceStages</c> and so lets photo gating pass
/// on Completed; it refuses one too large, not a JPEG, badly signed or signed for another order, answers a repeat as a
/// duplicate, and reaches a contractor's order only through the contractor's grant (XD01-641).
/// </summary>
public sealed class FieldWorkPhotoApiTests : IAsyncLifetime, IDisposable
{
    private static readonly Guid Coelba = Guid.Parse("c0e1ba00-0000-4000-8000-000000000652");
    private static readonly Guid Bimbo = Guid.Parse("b1b0b1b0-0000-4000-8000-000000000652");
    private const string Crew = "oid-coelba-crew";
    private const string BimboTechnician = "oid-bimbo-technician";
    private const string SigningKey = "test-field-work-evidence-signing-key-0652";
    private const string ItemCode = "US-EL-014";
    private const long MaxPhotoBytes = 4096;
    private static readonly DateTime Seeded = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly FakeGrantFeed _grantFeed = new();
    private readonly PhotoGatingRuleRegistry _rules = new();
    private string? _signingKey = SigningKey;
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
        await StartAsync();
    }

    private async Task StartAsync()
    {
        _server?.Dispose();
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

        services.AddOrderTypeRegistry(FieldWorkOrderTypes.RegisterAll);
        services.AddDbContext<ServiceOrderDbContext>(options => options
            .UseSqlite(_connection)
            .ReplaceService<IModelCustomizer, RowVersionDefaultModelCustomizer>());
        services.AddScoped<IServiceOrderRepository>(sp => new ValidatingServiceOrderRepository(
            new EFServiceOrderRepository(sp.GetRequiredService<ServiceOrderDbContext>(), orderTypeRegistry: sp.GetRequiredService<OrderTypeRegistry>()),
            sp.GetRequiredService<OrderTypeRegistry>()));
        services.AddFieldServicePersistence((options, connection) => options.UseSqlite(connection));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(_rules);
        services.AddScoped<IFieldWorkTransitionGuard, PhotoGatingTransitionGuard>();
        services.AddSingleton(Options.Create(new FieldWorkEvidenceOptions { SigningKey = _signingKey, MaxPhotoBytes = MaxPhotoBytes }));

        services.AddServiceOrderRules();
        services.AddScoped<IMirroredCrossOrganizationEntitlements, EFMirroredCrossOrganizationEntitlements>();
        services.AddFieldServiceCrossOrganizationAccess();
    }

    private static void ConfigureApp(IApplicationBuilder app)
    {
        using (var scope = app.ApplicationServices.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ServiceOrderDbContext>();
            if (db.Database.EnsureCreated())
            {
                db.Database.ExecuteSqlRaw("""
                    CREATE TRIGGER ServiceOrders_RowVersion_Update AFTER UPDATE ON ServiceOrders
                    BEGIN
                        UPDATE ServiceOrders SET RowVersion = randomblob(8) WHERE rowid = NEW.rowid;
                    END;
                    """);
                FieldServiceSqliteSchema.Create(scope.ServiceProvider.GetRequiredService<FieldServiceDbContext>());
            }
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
            endpoints.MapFieldWorkTransitionApi();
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

    private async Task SeedAsync(string id, string status, Dictionary<string, string>? attributes = null)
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
            Attributes = attributes ?? [],
        });
    }

    private async Task<ServiceOrder> ReadAsync(string id)
    {
        using var scope = _server.Services.CreateScope();
        return (ServiceOrder)(await scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>().GetByIdAsync(id))!;
    }

    private async Task<int> StoredPhotosAsync()
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM field_work_photos";
        return Convert.ToInt32(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private HttpClient Client(Guid organization, string oid)
    {
        var client = _server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Org-Id", organization.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Oid", oid);
        return client;
    }

    private static byte[] SignedPhoto(string orderId, string key, byte marker = 0x01)
    {
        byte[] raw = [0xFF, 0xD8, 0xFF, 0xDB, marker, 0x02, 0x03, 0xFF, 0xD9];
        var capturedAt = new DateTimeOffset(2026, 12, 11, 14, 0, 0, TimeSpan.Zero);
        var signature = EvidenceHmacSigner.ComputeSignature(raw, -12.97, -38.5, capturedAt, orderId, key);
        var descriptor = new EvidenceSignatureDescriptor(signature, -12.97, -38.5, capturedAt, orderId);
        return JpegExifImageDescriptionCodec.WriteImageDescription(raw, descriptor.ToDescriptorString());
    }

    private static string OrderKey(string orderId) => FieldWorkEvidenceKeys.Derive(SigningKey, Coelba, orderId);

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, string orderId, byte[] photo, string stage = "Before", string itemCode = ItemCode)
    {
        var content = new ByteArrayContent(photo);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return client.PostAsync(
            new Uri($"/api/field-service/orders/{orderId}/photos?stage={stage}&itemCode={itemCode}", UriKind.Relative), content);
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed record UploadAnswer(Guid PhotoId, string ServiceOrderId, string Stage, string ItemCode, string ContentHash, bool Duplicate, byte[] RowVersion);

    private sealed record KeyAnswer(string ServiceOrderId, string Key);

    private sealed record TransitionRequest(string NewStatus, byte[] RowVersion);

    // ── Upload ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Upload_SignedWithTheOrdersKey_IsStoredAndNamedInThePhotoEvidence()
    {
        await SeedAsync("fw-1", FieldWorkStatus.InProgress);
        using var client = Client(Coelba, Crew);

        var response = await UploadAsync(client, "fw-1", SignedPhoto("fw-1", OrderKey("fw-1")), stage: "during");

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var answer = (await response.Content.ReadFromJsonAsync<UploadAnswer>())!;
        answer.Duplicate.Should().BeFalse();
        answer.Stage.Should().Be("During");
        var order = await ReadAsync("fw-1");
        answer.RowVersion.Should().Equal(order.RowVersion, "the device's next transition presents the RowVersion the upload left");
        ServiceOrderPhotoEvidenceAttributes.ReadEvidenceStages(order.Attributes)
            .Should().ContainSingle().Which.Should().Be((ItemCode, PhotoGatingStage.During,
                EvidenceSignatureOf(SignedPhoto("fw-1", OrderKey("fw-1")))));
        (await StoredPhotosAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Upload_Repeated_IsADuplicateAndChangesNothing()
    {
        await SeedAsync("fw-1", FieldWorkStatus.InProgress);
        using var client = Client(Coelba, Crew);
        var photo = SignedPhoto("fw-1", OrderKey("fw-1"));
        var first = (await (await UploadAsync(client, "fw-1", photo)).Content.ReadFromJsonAsync<UploadAnswer>())!;
        var before = await ReadAsync("fw-1");

        var again = await UploadAsync(client, "fw-1", photo);

        again.StatusCode.Should().Be(HttpStatusCode.OK);
        var answer = (await again.Content.ReadFromJsonAsync<UploadAnswer>())!;
        answer.Duplicate.Should().BeTrue();
        answer.PhotoId.Should().Be(first.PhotoId);
        (await ReadAsync("fw-1")).RowVersion.Should().Equal(before.RowVersion);
        (await StoredPhotosAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Upload_LargerThanTheLimit_Is413AndStoresNothing()
    {
        await SeedAsync("fw-1", FieldWorkStatus.InProgress);
        using var client = Client(Coelba, Crew);
        var oversized = new byte[MaxPhotoBytes + 1];
        oversized[0] = 0xFF;
        oversized[1] = 0xD8;
        oversized[2] = 0xFF;

        var response = await UploadAsync(client, "fw-1", oversized);

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await ProblemCodeAsync(response)).Should().Be(FieldWorkPhotoRestApiExtensions.PhotoTooLargeCode);
        (await StoredPhotosAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Upload_NotAJpeg_Is415()
    {
        await SeedAsync("fw-1", FieldWorkStatus.InProgress);
        using var client = Client(Coelba, Crew);

        var response = await UploadAsync(client, "fw-1", "%PDF-1.7"u8.ToArray());

        response.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        (await ProblemCodeAsync(response)).Should().Be(FieldWorkPhotoRestApiExtensions.PhotoNotJpegCode);
    }

    [Fact]
    public async Task Upload_SignedWithAnotherKey_Is422AndLeavesTheOrderAlone()
    {
        await SeedAsync("fw-1", FieldWorkStatus.InProgress);
        using var client = Client(Coelba, Crew);
        var before = await ReadAsync("fw-1");

        var response = await UploadAsync(client, "fw-1", SignedPhoto("fw-1", "a-key-the-server-never-issued"));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ProblemCodeAsync(response)).Should().Be(FieldWorkPhotoRestApiExtensions.PhotoSignatureInvalidCode);
        (await ReadAsync("fw-1")).RowVersion.Should().Equal(before.RowVersion);
        (await StoredPhotosAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Upload_TamperedAfterSigning_Is422()
    {
        await SeedAsync("fw-1", FieldWorkStatus.InProgress);
        using var client = Client(Coelba, Crew);
        var photo = SignedPhoto("fw-1", OrderKey("fw-1"));
        photo[^3] ^= 0x7F;

        var response = await UploadAsync(client, "fw-1", photo);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ProblemCodeAsync(response)).Should().Be(FieldWorkPhotoRestApiExtensions.PhotoSignatureInvalidCode);
    }

    [Fact]
    public async Task Upload_SignedForAnotherOrder_Is422()
    {
        await SeedAsync("fw-1", FieldWorkStatus.InProgress);
        await SeedAsync("fw-2", FieldWorkStatus.InProgress);
        using var client = Client(Coelba, Crew);

        // Signed with fw-1's own key but naming fw-2: the key verifies nothing but fw-1's photos.
        var response = await UploadAsync(client, "fw-1", SignedPhoto("fw-2", OrderKey("fw-1")));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ProblemCodeAsync(response)).Should().Be(FieldWorkPhotoRestApiExtensions.PhotoOrderMismatchCode);
    }

    [Theory]
    [InlineData("Sideways", ItemCode)]
    [InlineData("1", ItemCode)]
    [InlineData("Before", " ")]
    public async Task Upload_WithoutAValidStageOrItem_Is400(string stage, string itemCode)
    {
        await SeedAsync("fw-1", FieldWorkStatus.InProgress);
        using var client = Client(Coelba, Crew);

        var response = await UploadAsync(client, "fw-1", SignedPhoto("fw-1", OrderKey("fw-1")), stage, Uri.EscapeDataString(itemCode));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(response)).Should().Be(FieldWorkPhotoRestApiExtensions.PhotoInvalidCode);
    }

    [Fact]
    public async Task Upload_OfAnotherOrganizationsOrder_WithoutAGrant_Is404()
    {
        await SeedAsync("fw-1", FieldWorkStatus.InProgress);
        using var client = Client(Bimbo, BimboTechnician);

        var response = await UploadAsync(client, "fw-1", SignedPhoto("fw-1", OrderKey("fw-1")));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StoredPhotosAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Upload_ByAContractorUnderItsGrant_IsStoredUnderTheContractorAndReadByTheOrdersOrganization()
    {
        await SeedAsync("fw-1", FieldWorkStatus.InProgress);
        await GrantBimboAsync();
        using var technician = Client(Bimbo, BimboTechnician);

        var key = (await technician.GetFromJsonAsync<KeyAnswer>(new Uri("/api/field-service/orders/fw-1/evidence-key", UriKind.Relative)))!;
        var photo = SignedPhoto("fw-1", key.Key);
        var response = await UploadAsync(technician, "fw-1", photo);
        using var crew = Client(Coelba, Crew);
        var seenByTheOrdersOrganization = await UploadAsync(crew, "fw-1", photo);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await seenByTheOrdersOrganization.Content.ReadFromJsonAsync<UploadAnswer>())!.Duplicate
            .Should().BeTrue("the order's organization reads the photo its contractor uploaded");
        await using var command = _connection.CreateCommand();
        command.CommandText = "SELECT OrganizationId, OrderOrganizationId FROM field_work_photos";
        await using var reader = await command.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();
        reader.GetGuid(0).Should().Be(Bimbo);
        reader.GetGuid(1).Should().Be(Coelba);
    }

    // ── Evidence key ─────────────────────────────────────────────────────────

    [Fact]
    public async Task EvidenceKey_IsTheOrdersDerivedKey_AndReachesOnlyAWorkableOrder()
    {
        await SeedAsync("fw-1", FieldWorkStatus.InProgress);
        using var crew = Client(Coelba, Crew);
        using var outsider = Client(Bimbo, BimboTechnician);

        var key = await crew.GetFromJsonAsync<KeyAnswer>(new Uri("/api/field-service/orders/fw-1/evidence-key", UriKind.Relative));
        var refused = await outsider.GetAsync(new Uri("/api/field-service/orders/fw-1/evidence-key", UriKind.Relative));

        key!.Key.Should().Be(OrderKey("fw-1"));
        OrderKey("fw-2").Should().NotBe(key.Key, "every order has a key of its own");
        refused.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task WithoutASigningKey_BothRoutesAre503()
    {
        _signingKey = null;
        await StartAsync();
        await SeedAsync("fw-1", FieldWorkStatus.InProgress);
        using var client = Client(Coelba, Crew);

        var key = await client.GetAsync(new Uri("/api/field-service/orders/fw-1/evidence-key", UriKind.Relative));
        var upload = await UploadAsync(client, "fw-1", SignedPhoto("fw-1", OrderKey("fw-1")));

        key.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        upload.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ProblemCodeAsync(upload)).Should().Be(FieldWorkPhotoRestApiExtensions.EvidenceUnconfiguredCode);
    }

    // ── Photo gating ─────────────────────────────────────────────────────────

    [Fact]
    public async Task PhotoGating_OnCompleted_PassesOnceTheRequiredPhotosAreUploaded()
    {
        _rules.Register(new PhotoGatingRule(ItemCode, new HashSet<PhotoGatingStage> { PhotoGatingStage.Before, PhotoGatingStage.After }));
        await SeedAsync("fw-1", FieldWorkStatus.InProgress, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ServiceOrderBoqAttributes.BoqLinesKey] = $$"""[{"itemCode":"{{ItemCode}}","quantity":1}]""",
        });
        using var client = Client(Coelba, Crew);
        var transitionUri = new Uri("/api/field-service/orders/fw-1/field-work-transition", UriKind.Relative);

        var refused = await client.PostAsJsonAsync(transitionUri, new TransitionRequest(FieldWorkStatus.Completed, (await ReadAsync("fw-1")).RowVersion));
        await UploadAsync(client, "fw-1", SignedPhoto("fw-1", OrderKey("fw-1"), marker: 0x01), stage: "Before");
        var after = await UploadAsync(client, "fw-1", SignedPhoto("fw-1", OrderKey("fw-1"), marker: 0x02), stage: "After");
        var rowVersion = (await after.Content.ReadFromJsonAsync<UploadAnswer>())!.RowVersion;
        var completed = await client.PostAsJsonAsync(transitionUri, new TransitionRequest(FieldWorkStatus.Completed, rowVersion));

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, "no photo evidence yet");
        completed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadAsync("fw-1")).Status.Should().Be(FieldWorkStatus.Completed);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static string EvidenceSignatureOf(byte[] photo)
    {
        JpegExifImageDescriptionCodec.TryReadImageDescription(photo, out var raw).Should().BeTrue();
        EvidenceSignatureDescriptor.TryParse(raw, out var descriptor).Should().BeTrue();
        return descriptor!.Signature;
    }

    private async Task GrantBimboAsync()
    {
        _grantFeed.Add(new OrganizationGrantSyncEntry
        {
            SequenceNumber = 0,
            GrantId = Guid.NewGuid(),
            GranteeOrganizationId = Bimbo,
            ResourceOrganizationId = Coelba,
            ResourceType = "ServiceOrder",
            IsActive = true,
            AllowedActions = ["serviceorders:view", "serviceorders:execute", "serviceorders:complete"],
            RequiresScopedRole = false,
            OrderTypeIds = [FieldWorkOrderTypes.FieldWorkId],
        });
        using var worker = new OrganizationGrantSyncWorker(
            _server.Services.GetRequiredService<IServiceScopeFactory>(), _grantFeed, TimeProvider.System,
            Options.Create(new OrganizationGrantSyncOptions()), NullLogger<OrganizationGrantSyncWorker>.Instance);
        await worker.SyncNextBatchAsync();
    }
}
