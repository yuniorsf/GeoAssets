using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Models;
using GeoAssets.FieldService.Server;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Directory;
using GeoAssets.NeutralOperator.Application;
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
/// Integration coverage for <c>FieldServiceSyncRestApiExtensions</c> (XD01-208's AC: "Covered by
/// integration tests"). Same SQLite-backed real-DI/HTTP pattern as
/// <see cref="ContractorUsLedgerApiTests"/> — the tenant-isolation mechanism under test is
/// <see cref="ServiceOrderDbContext"/>'s EF Core global query filter (pull) plus this endpoint's
/// own explicit <c>OrganizationId</c> check (push), not Row-Level Security.
///
/// Seeds ServiceOrders directly through <see cref="IServiceOrderRepository"/> resolved from the
/// test server's own DI container — this host deliberately maps no order-creation endpoint (see
/// <c>FieldServiceSyncRestApiExtensions</c>' own doc comment), so there's no HTTP route to seed
/// through.
/// </summary>
public sealed class FieldServiceSyncApiTests : IAsyncLifetime, IDisposable
{
    private const string OrganizationClaimType = "org_id";
    private static readonly Guid TenantA = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid TenantB = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly FakeGeoCoreClient _geoCoreClient = new();
    private readonly FakeOrganizationScopedGeoCoreClient _scopedGeoCoreClient = new();
    private readonly RecordingDisplayNameDirectory _displayNames = new();
    private TestServer _server = null!;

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

    /// <summary>Captures every <see cref="ExecuteAssetDeltaBatchAsync"/> call so XD01-260's pole
    /// census creation path can assert on the mutation it staged, without a real Core GeoAssets
    /// Server.</summary>
    private sealed class FakeGeoCoreClient : IGeoCoreClient
    {
        public readonly List<AssetMutationBatchRequestedEvent> AppliedBatches = [];

        /// <summary>When set, <see cref="ExecuteAssetDeltaBatchAsync"/> throws it instead of applying the batch.</summary>
        public Exception? Failure { get; set; }

        public Task<GeoFeature?> GetFeatureByIdAsync(string id, CancellationToken ct = default) =>
            Task.FromResult<GeoFeature?>(null);

        public Task<PagedResult<GeoFeature>> QueryFeaturesAsync(AssetQuery query, CancellationToken ct = default) =>
            Task.FromResult(new PagedResult<GeoFeature> { Items = [], TotalCount = 0 });

        public Task<IReadOnlyList<string>> GetNeighborIdsAsync(string featureId, string? edgeKind = null, string? targetAssetTypeId = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetNeighborIdsBatchAsync(IReadOnlyList<string> featureIds, string? edgeKind = null, string? targetAssetTypeId = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal));

        public Task<AssetBatchAppliedEvent> ExecuteAssetDeltaBatchAsync(AssetMutationBatchRequestedEvent batch, CancellationToken ct = default)
        {
            if (Failure is not null) return Task.FromException<AssetBatchAppliedEvent>(Failure);
            AppliedBatches.Add(batch);
            return Task.FromResult(AssetBatchAppliedEvent.Create(
                batch.BatchId, batch.CatalogInstanceId, batch.OrganizationId, batch.RequestedByService, batch.PerformedByUserId,
                appliedItems: [], timeProvider: TimeProvider.System, sourceOrderId: batch.SourceOrderId, sourceOrderTypeId: batch.SourceOrderTypeId));
        }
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
                            new ClaimMapping { OrganizationIdClaimTypes = [OrganizationClaimType] }));
                    services.AddScoped<ITenantContext, TokenClaimTenantContext>();

                    services.AddDbContext<ServiceOrderDbContext>(options => options
                        .UseSqlite(_connection)
                        .ReplaceService<IModelCustomizer, RowVersionDefaultModelCustomizer>());
                    services.AddScoped<IServiceOrderRepository>(sp =>
                        new ValidatingServiceOrderRepository(new EFServiceOrderRepository(sp.GetRequiredService<ServiceOrderDbContext>())));
                    services.AddSingleton<IGeoCoreClient>(_geoCoreClient);
                    services.AddSingleton<IOrganizationScopedGeoCoreClient>(_scopedGeoCoreClient);
                    services.AddSingleton<IIdentityDisplayNameDirectory>(_displayNames);
                    services.AddSingleton(TimeProvider.System);

                    // XD01-328: the sync routes' cross-organization access, over mirrors left empty here — these
                    // own-tenant facts are the regression suite; FieldServiceCrossOrganizationSyncApiTests covers the rest.
                    services.AddServiceOrderRules();
                    services.AddScoped<IMirroredCrossOrganizationEntitlements, EFMirroredCrossOrganizationEntitlements>();
                    services.AddFieldServiceCrossOrganizationAccess();
                });
                webHost.Configure(app =>
                {
                    using (var scope = app.ApplicationServices.CreateScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<ServiceOrderDbContext>();
                        db.Database.EnsureCreated();

                        // SQLite has no native auto-updating rowversion column — this trigger is
                        // what makes ServiceOrders.RowVersion actually change on every UPDATE, so
                        // Push_StaleRowVersion_ReturnsConflictResult exercises a real optimistic-
                        // concurrency conflict (mirrors SqliteFixture in GeoAssets.Workflow.EFCore.Tests;
                        // not reused directly since this test project has no reference to that one).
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
                                [new Claim(OrganizationClaimType, orgId.ToString())], "TestScheme"));
                        await next();
                    });
                    app.UseRouting();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapFieldServiceSyncApi());
                });
            })
            .StartAsync();

        _server = host.GetTestServer();
    }

    /// <summary>Seeds one ServiceOrder directly through the repository (bypassing HTTP — see class doc comment) under the given tenant, with the given CreatedAt/UpdatedAt.</summary>
    private async Task<ServiceOrder> SeedAsync(
        Guid organizationId, string id, DateTime createdAt, DateTime? updatedAt = null, string status = ServiceOrderStatus.Draft, string createdBy = "tester")
    {
        using var scope = _server.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>();

        var order = new ServiceOrder
        {
            Id = id,
            Title = $"Order {id}",
            OrderTypeId = "type-a",
            CreatedBy = createdBy,
            Status = status,
            OrganizationId = organizationId,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
        };
        await repo.AddAsync(order).ConfigureAwait(false);
        return order;
    }

    private HttpClient CreateClient(Guid tenant)
    {
        var client = _server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Org-Id", tenant.ToString());
        return client;
    }

    private static Uri PullUri(DateTime sinceUtc) =>
        new($"/api/field-service/sync/service-orders?sinceUtc={Uri.EscapeDataString(sinceUtc.ToString("O"))}", UriKind.Relative);

    private static readonly Uri PushUri = new("/api/field-service/sync/service-orders", UriKind.Relative);

    [Fact]
    public async Task Pull_ReturnsOrdersModifiedSinceTimestamp_ScopedToOwnTenant()
    {
        await SeedAsync(TenantA, "old-order", new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await SeedAsync(TenantA, "new-order", new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        await SeedAsync(TenantB, "other-tenant-order", new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));

        using var client = CreateClient(TenantA);
        var response = await client.GetAsync(PullUri(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var orders = await response.Content.ReadFromJsonAsync<List<ServiceOrder>>();
        orders!.Select(o => o.Id).Should().BeEquivalentTo(["new-order"]);
    }

    [Fact]
    public async Task Pull_NamesTheOrdersCreatorAndOrganization_ThroughOneDirectoryCall()
    {
        await SeedAsync(TenantA, "named-1", new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), createdBy: RecordingDisplayNameDirectory.Ada);
        await SeedAsync(TenantA, "named-2", new DateTime(2026, 6, 2, 0, 0, 0, DateTimeKind.Utc), createdBy: RecordingDisplayNameDirectory.Ada);
        await SeedAsync(TenantA, "by-a-system", new DateTime(2026, 6, 3, 0, 0, 0, DateTimeKind.Utc));
        _displayNames.Organizations[TenantA] = "Tenant A";

        using var client = CreateClient(TenantA);
        var orders = await (await client.GetAsync(PullUri(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc))))
            .Content.ReadFromJsonAsync<List<ServiceOrder>>();

        orders!.Single(o => string.Equals(o.Id, "named-1", StringComparison.Ordinal)).CreatedByName.Should().Be("Ada Lovelace");
        orders!.Single(o => string.Equals(o.Id, "named-2", StringComparison.Ordinal)).CreatedByName.Should().Be("Ada Lovelace");
        orders!.Single(o => string.Equals(o.Id, "by-a-system", StringComparison.Ordinal)).CreatedByName.Should().BeNull();
        orders!.Should().OnlyContain(o => string.Equals(o.OrganizationName, "Tenant A", StringComparison.Ordinal));
        _displayNames.Requests.Should().Be(1);
    }

    [Fact]
    public async Task Pull_IncludesOrderUpdatedSinceEvenIfCreatedEarlier()
    {
        await SeedAsync(TenantA, "edited-order",
            createdAt: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            updatedAt: new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));

        using var client = CreateClient(TenantA);
        var response = await client.GetAsync(PullUri(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        var orders = await response.Content.ReadFromJsonAsync<List<ServiceOrder>>();

        orders!.Should().ContainSingle(o => o.Id == "edited-order");
    }

    [Fact]
    public async Task Push_UpdateExistingOwnOrder_Succeeds()
    {
        var seeded = await SeedAsync(TenantA, "order-1", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        seeded.Status = ServiceOrderStatus.Pending; // valid transition from the seeded Draft default

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem> { new(seeded, "idem-1") });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var results = await response.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>();
        results!.Should().ContainSingle(r => r.Id == "order-1" && r.Success && !r.Duplicate);
    }

    [Fact]
    public async Task Push_UnknownOrderId_ReturnsFailureResult()
    {
        var phantom = new ServiceOrder { Id = "does-not-exist", Title = "x", OrderTypeId = "type-a", CreatedBy = "tester", OrganizationId = TenantA };

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem> { new(phantom, "idem-1") });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var results = await response.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>();
        results!.Should().ContainSingle(r => r.Id == "does-not-exist" && !r.Success);
    }

    [Fact]
    public async Task Push_DifferentTenantsOrder_FailsAndDoesNotMutate()
    {
        var seeded = await SeedAsync(TenantA, "order-1", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var tampered = new ServiceOrder
        {
            Id = seeded.Id,
            Title = "TAMPERED",
            OrderTypeId = seeded.OrderTypeId,
            CreatedBy = seeded.CreatedBy,
            OrganizationId = seeded.OrganizationId,
            RowVersion = seeded.RowVersion,
        };

        using var attackerClient = CreateClient(TenantB);
        var response = await attackerClient.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem> { new(tampered, "idem-1") });
        var results = await response.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>();

        results!.Should().ContainSingle(r => r.Id == "order-1" && !r.Success,
            "a cross-tenant push must fail, and look like 'not found' rather than disclosing that the order exists under another tenant");

        using var ownerClient = CreateClient(TenantA);
        var pullResponse = await ownerClient.GetAsync(PullUri(DateTime.MinValue));
        var orders = await pullResponse.Content.ReadFromJsonAsync<List<ServiceOrder>>();
        orders!.Single(o => string.Equals(o.Id, "order-1", StringComparison.Ordinal)).Title.Should().NotBe("TAMPERED");
    }

    [Fact]
    public async Task Push_StaleRowVersion_ReturnsConflictResult()
    {
        // Seeded as Pending so the first writer's Pending -> InProgress transition below is valid.
        await SeedAsync(TenantA, "order-1", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), status: ServiceOrderStatus.Pending);

        ServiceOrder staleClientCopy;
        using (var scope = _server.Services.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>();

            // Simulates the mobile client's last pull, capturing the RowVersion token as of then.
            staleClientCopy = (ServiceOrder)(await repo.GetByIdAsync("order-1"))!;

            // A second writer commits a change first, advancing RowVersion server-side.
            var firstWriterCopy = (ServiceOrder)(await repo.GetByIdAsync("order-1"))!;
            firstWriterCopy.Status = ServiceOrderStatus.InProgress;
            await repo.UpdateAsync(firstWriterCopy);
        }

        // The mobile client pushes its own change (a status valid from the server's current
        // InProgress state) using the now-stale RowVersion it last pulled.
        staleClientCopy.Status = ServiceOrderStatus.Completed;
        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem> { new(staleClientCopy, "idem-1") });
        var results = await response.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>();

        results!.Should().ContainSingle(r => r.Id == "order-1" && !r.Success && r.Error!.Contains("Conflict", StringComparison.Ordinal));
    }

    /// <summary>
    /// XD01-236's AC: "A batch of queued offline actions replays against the server exactly
    /// once each (idempotency key dedup verified)." Simulates a reconnect burst replaying the
    /// exact same push (the client never saw the first attempt's ack): the second call with the
    /// same idempotency key must not re-apply the mutation (RowVersion stays what the first
    /// call's own successful write advanced it to) or spuriously conflict.
    /// </summary>
    [Fact]
    public async Task Push_SameIdempotencyKeyTwice_SecondCallIsDedupedAndFlaggedDuplicate()
    {
        var seeded = await SeedAsync(TenantA, "order-1", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        seeded.Status = ServiceOrderStatus.Pending;

        using var client = CreateClient(TenantA);
        var firstResponse = await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem> { new(seeded, "idem-replay-1") });
        var firstResults = await firstResponse.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>();
        firstResults!.Should().ContainSingle(r => r.Success && !r.Duplicate);

        // Client never saw the ack and replays the exact same payload/idempotency key.
        var secondResponse = await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem> { new(seeded, "idem-replay-1") });
        var secondResults = await secondResponse.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>();

        secondResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        secondResults!.Should().ContainSingle(r => r.Id == "order-1" && r.Success && r.Duplicate,
            "a replayed idempotency key must be recognized and short-circuited, not re-applied or rejected as a conflict");
    }

    /// <summary>XD01-236's AC: "Partial-batch failure doesn't corrupt local outbox state" — the
    /// server-side half of that guarantee: one item failing in a batch must not prevent the
    /// other item from being applied, and the response reports each independently.</summary>
    [Fact]
    public async Task Push_BatchWithOneFailingItem_OtherItemStillSucceeds()
    {
        var good = await SeedAsync(TenantA, "order-good", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        good.Status = ServiceOrderStatus.Pending;
        var phantom = new ServiceOrder { Id = "order-missing", Title = "x", OrderTypeId = "type-a", CreatedBy = "tester", OrganizationId = TenantA };

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem>
        {
            new(good, "idem-good"),
            new(phantom, "idem-missing"),
        });
        var results = await response.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>();

        results!.Should().HaveCount(2);
        results!.Should().ContainSingle(r => r.Id == "order-good" && r.Success);
        results!.Should().ContainSingle(r => r.Id == "order-missing" && !r.Success);
    }

    /// <summary>
    /// XD01-260's AC: "The synced submission updates the pole's slot occupancy in geo_entity."
    /// A pole census inspection is the one order type this field client originates itself
    /// (never pre-dispatched/seeded) — its first push must create it AND stage the geo_entity
    /// mutation, rather than the generic "unknown order id" failure every other order type gets.
    /// </summary>
    [Fact]
    public async Task Push_NewPoleCensusInspection_CreatesOrderAndAppliesSlotOccupancyMutation()
    {
        var pole = new GeoFeature { Id = "pole-1", Properties = new() { AssetTypeId = "neutral-pole" } };
        _scopedGeoCoreClient.Features["pole-1"] = pole;
        var order = new ServiceOrder
        {
            Id = "census-1",
            Title = "Pole census — pole-1",
            OrderTypeId = PoleCensusOrderTypes.PoleCensusInspectionId,
            CreatedBy = "tech-1",
            OrganizationId = TenantA,
            Features = [pole],
            Attributes = new(StringComparer.Ordinal)
            {
                ["structuralCondition"] = "Fair",
                ["band500mmCompliant"] = "true",
                ["clearanceMeasurements"] = """{"groundToLowestCableMeters": 4.8, "powerToCommunicationBandMeters": 0.55}""",
                ["occupants"] = """[{"slotIndex": 1, "status": "AuthorizedContracted", "operatorCnpj": "12345678000190"}]""",
                ["unauthorizedCableDetected"] = "false",
            },
        };

        using var client = CreateClient(TenantA);
        var response = await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem> { new(order, "idem-census-1") });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var results = await response.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>();
        results!.Should().ContainSingle(r => r.Id == "census-1" && r.Success);

        _geoCoreClient.AppliedBatches.Should().ContainSingle();
        _geoCoreClient.AppliedBatches[0].OrganizationId.Should().Be(Guid.Empty, "a shared pole is written in the shared catalog (XD01-670)");
        _scopedGeoCoreClient.FeatureCalls.Should().Equal((TenantA, "pole-1"));
        var mutation = _geoCoreClient.AppliedBatches[0].Mutations.Should().ContainSingle().Subject;
        mutation.FeatureId.Should().Be("pole-1");
        mutation.CustomAttributes["structuralCondition"].Should().Be("Fair");
        mutation.CustomAttributes["occupants"].Should().Contain("AuthorizedContracted");

        using var pullClient = CreateClient(TenantA);
        var pullResponse = await pullClient.GetAsync(PullUri(DateTime.MinValue));
        var pulled = await pullResponse.Content.ReadFromJsonAsync<List<ServiceOrder>>();
        pulled!.Should().ContainSingle(o => o.Id == "census-1");
    }

    /// <summary>
    /// XD01-637: the census's first push is stored with its idempotency key, so a replay of that
    /// push (the device never saw the ack) is answered as a duplicate — the stored order is not
    /// written again and no second slot-occupancy batch goes to the kernel.
    /// </summary>
    [Fact]
    public async Task Push_SamePoleCensusTwiceWithOneKey_SecondIsADuplicate_ChangesNothing_AndSendsNoSecondBatch()
    {
        VisiblePole("pole-of-census-2", owner: Guid.Empty);
        using var client = CreateClient(TenantA);
        var first = await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem> { new(NewPoleCensus("census-2"), "idem-census-2") });
        (await first.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>())!
            .Should().ContainSingle(r => r.Id == "census-2" && r.Success && !r.Duplicate);
        var stored = await GetStoredAsync("census-2");
        stored.Attributes[FieldServiceSyncRestApiExtensions.LastPushIdempotencyKeyAttribute].Should().Be("idem-census-2");

        var replay = await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem> { new(NewPoleCensus("census-2"), "idem-census-2") });

        replay.StatusCode.Should().Be(HttpStatusCode.OK);
        (await replay.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>())!
            .Should().ContainSingle(r => r.Id == "census-2" && r.Success && r.Duplicate);
        var afterReplay = await GetStoredAsync("census-2");
        afterReplay.RowVersion.Should().Equal(stored.RowVersion, "a replay must not write the stored census again");
        afterReplay.Attributes.Should().BeEquivalentTo(stored.Attributes);
        _geoCoreClient.AppliedBatches.Should().ContainSingle("only the first push projects the census onto the pole");
    }

    /// <summary>
    /// XD01-637: a later push of an already-synced census under another idempotency key is a new
    /// edit — it follows the normal update path (applied, not a duplicate, its key stamped) and,
    /// like every update, sends no slot-occupancy batch of its own.
    /// </summary>
    [Fact]
    public async Task Push_SyncedPoleCensusWithAnotherKey_FollowsTheUpdatePath()
    {
        VisiblePole("pole-of-census-3", owner: Guid.Empty);
        using var client = CreateClient(TenantA);
        await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem> { new(NewPoleCensus("census-3"), "idem-census-3a") });
        var pulled = (await (await client.GetAsync(PullUri(DateTime.MinValue))).Content.ReadFromJsonAsync<List<ServiceOrder>>())!
            .Single(o => string.Equals(o.Id, "census-3", StringComparison.Ordinal));
        pulled.Attributes["structuralCondition"] = "Poor";

        var response = await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem> { new(pulled, "idem-census-3b") });

        (await response.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>())!
            .Should().ContainSingle(r => r.Id == "census-3" && r.Success && !r.Duplicate);
        var stored = await GetStoredAsync("census-3");
        stored.Attributes["structuralCondition"].Should().Be("Poor");
        stored.Attributes[FieldServiceSyncRestApiExtensions.LastPushIdempotencyKeyAttribute].Should().Be("idem-census-3b");
        _geoCoreClient.AppliedBatches.Should().ContainSingle();
    }

    /// <summary>
    /// XD01-670: a census of a pole another organization owns (a distributor's, visible to the census organization) is
    /// written under that owner — the kernel applies a service caller's batch under the organization it names, and the
    /// census organization's own catalog doesn't hold the pole.
    /// </summary>
    [Fact]
    public async Task Push_NewPoleCensusOfAnotherOrganizationsPole_AddressesTheBatchToThePolesOwner()
    {
        VisiblePole("pole-of-census-4", owner: TenantB);
        using var client = CreateClient(TenantA);

        var response = await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem> { new(NewPoleCensus("census-4"), "idem-census-4") });

        (await response.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>())!
            .Should().ContainSingle(r => r.Id == "census-4" && r.Success);
        _geoCoreClient.AppliedBatches.Should().ContainSingle().Which.OrganizationId.Should().Be(TenantB);
        (await GetStoredAsync("census-4")).OrganizationId.Should().Be(TenantA, "the census itself stays the census organization's");
    }

    /// <summary>XD01-670: a pole the census organization can't see is never written; the census is still recorded and
    /// the item answers why.</summary>
    [Fact]
    public async Task Push_NewPoleCensusOfAPoleNotVisible_RecordsTheCensus_SendsNoBatch_AndAnswersAPerItemError()
    {
        using var client = CreateClient(TenantA);

        var response = await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem> { new(NewPoleCensus("census-5"), "idem-census-5") });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = (await response.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>())!.Should().ContainSingle().Subject;
        result.Success.Should().BeFalse();
        result.Error.Should().Contain("Census recorded").And.Contain("not visible");
        _geoCoreClient.AppliedBatches.Should().BeEmpty();
        (await GetStoredAsync("census-5")).OrganizationId.Should().Be(TenantA);
    }

    /// <summary>XD01-670: a kernel that refuses the batch (or can't be reached) is that item's error — never a 500 for
    /// the whole push — and the census stays recorded.</summary>
    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Push_NewPoleCensusTheKernelRefuses_IsAPerItemError_NotAFailedPush(HttpStatusCode kernelStatus)
    {
        VisiblePole("pole-of-census-6", owner: Guid.Empty);
        _geoCoreClient.Failure = new HttpRequestException("kernel refused", inner: null, kernelStatus);
        var other = await SeedAsync(TenantA, "other-6", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        other.Status = ServiceOrderStatus.Pending;
        using var client = CreateClient(TenantA);

        var response = await client.PostAsJsonAsync(PushUri, new List<PushServiceOrderItem>
        {
            new(NewPoleCensus("census-6"), "idem-census-6"),
            new(other, "idem-other-6"),
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var results = (await response.Content.ReadFromJsonAsync<List<PushServiceOrderResult>>())!;
        results.Should().HaveCount(2);
        results[0].Success.Should().BeFalse();
        results[0].Error.Should().Contain("Census recorded").And.Contain("write-back failed");
        results[1].Success.Should().BeTrue("the rest of the push is still applied");
        (await GetStoredAsync("census-6")).OrganizationId.Should().Be(TenantA);
    }

    private void VisiblePole(string id, Guid owner) =>
        _scopedGeoCoreClient.Features[id] = new GeoFeature { Id = id, Properties = new() { AssetTypeId = "neutral-pole", OrganizationId = owner } };

    private static ServiceOrder NewPoleCensus(string id) => new()
    {
        Id = id,
        Title = $"Pole census — {id}",
        OrderTypeId = PoleCensusOrderTypes.PoleCensusInspectionId,
        CreatedBy = "tech-1",
        OrganizationId = TenantA,
        Features = [new GeoFeature { Id = $"pole-of-{id}", Properties = new() { AssetTypeId = "neutral-pole" } }],
        Attributes = new(StringComparer.Ordinal)
        {
            ["structuralCondition"] = "Fair",
            ["band500mmCompliant"] = "true",
            ["clearanceMeasurements"] = """{"groundToLowestCableMeters": 4.8, "powerToCommunicationBandMeters": 0.55}""",
            ["occupants"] = """[{"slotIndex": 1, "status": "AuthorizedContracted", "operatorCnpj": "12345678000190"}]""",
            ["unauthorizedCableDetected"] = "false",
        },
    };

    private async Task<ServiceOrder> GetStoredAsync(string id)
    {
        using var scope = _server.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IServiceOrderRepository>();
        return (ServiceOrder)(await repo.GetByIdAsync(id))!;
    }

    [Fact]
    public async Task Pull_NoAuthenticatedPrincipal_Returns401()
    {
        using var client = _server.CreateClient();

        var response = await client.GetAsync(PullUri(DateTime.MinValue));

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

    /// <summary>XD01-682: names one user and the organizations a test adds, and counts the lookups.</summary>
    private sealed class RecordingDisplayNameDirectory : IIdentityDisplayNameDirectory
    {
        public const string Ada = "a0a0a0a0-0000-4000-8000-000000000682";

        public Dictionary<Guid, string> Organizations { get; } = [];

        public int Requests { get; private set; }

        public Task<IdentityDisplayNames> ResolveAsync(IdentityDisplayNameRequest request, CancellationToken ct = default)
        {
            Requests++;
            var users = request.UserIds
                .Where(id => string.Equals(id, Ada, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(id => id, _ => "Ada Lovelace", StringComparer.OrdinalIgnoreCase);
            var organizations = request.OrganizationIds.Where(Organizations.ContainsKey).ToDictionary(id => id, id => Organizations[id]);
            return Task.FromResult(new IdentityDisplayNames(users, organizations));
        }
    }
}
