using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Recalculation;
using GeoAssets.IpBilling.Repositories;
using GeoAssets.IpBilling.Server;
using GeoAssets.Workflow.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace GeoAssets.Server.Tests;

/// <summary>
/// XD01-320: the Distribuidora recalculation and lamp-detail requirement routes
/// <c>IpBillingInspectionRecalculationRestApiExtensions</c> adds — preview, apply (400 without a token, 404, 409
/// <c>recalculation.stale</c>, 422 <c>recalculation.blocked</c>), the paged corrections and the
/// <c>lamp-detail-required-from</c> setter — and their permission boundary (<c>ip-billing:ledger-manual</c> for the
/// recalculation, <c>ip-billing:reference-manage</c> for the setter), evaluated as the host does through
/// <see cref="GeoPermissionPolicyExtensions.AddGeoPermissionPolicies"/> over the caller's permissions.
/// </summary>
public sealed class IpBillingInspectionRecalculationRoutingTests
{
    private const string Base = "/api/ip-billing/distribuidoras";
    private const string TokenHeader = "X-Test-Token";
    private const string LedgerUser = "ledger-user";
    private const string ReferenceUser = "reference-user";
    private const string NoPermissionUser = "no-permission";

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static readonly IReadOnlyDictionary<string, string[]> GrantedPermissions = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [LedgerUser] = [IpBillingInspectionRecalculationRestApiExtensions.LedgerPermission],
        [ReferenceUser] = [IpBillingInspectionRecalculationRestApiExtensions.ReferencePermission],
        [NoPermissionUser] = [],
    };

    private sealed class NoOpAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
            => Task.FromResult(AuthenticateResult.NoResult());
    }

    private sealed class NoOpMunicipioRepository : IMunicipioRepository
    {
        public Task<Municipio?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Municipio?>(null);
        public Task<Municipio?> GetByIbgeCodeAsync(string ibgeCode, CancellationToken ct = default) => Task.FromResult<Municipio?>(null);
        public Task<IReadOnlyList<Municipio>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Municipio>>([]);
        public Task AddAsync(Municipio municipio, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdateAsync(Municipio municipio, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveChangesAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>Answers each call with what the test set, and records the calls it got.</summary>
    private sealed class FakeRecalculationService : IInspectionRecalculationService
    {
        public Func<Guid, InspectionRecalculationPreview> Preview { get; set; } =
            _ => throw new InvalidOperationException("Preview was not expected.");

        public Func<Guid, string, string, InspectionRecalculationRun> Apply { get; set; } =
            (_, _, _) => throw new InvalidOperationException("Apply was not expected.");

        public Func<Guid, int, int, PagedResult<FaturamentoPostingCorrection>> Corrections { get; set; } =
            (_, _, _) => new PagedResult<FaturamentoPostingCorrection> { Items = [], TotalCount = 0 };

        public List<string> Calls { get; } = [];

        public List<(Guid Id, string Token, string RequestedBy)> ApplyCalls { get; } = [];

        public List<(Guid Id, int Page, int PageSize)> CorrectionCalls { get; } = [];

        public Task<InspectionRecalculationPreview> PreviewAsync(Guid distribuidoraId, CancellationToken ct = default)
        {
            Calls.Add(nameof(PreviewAsync));
            return Task.FromResult(Preview(distribuidoraId));
        }

        public Task<InspectionRecalculationRun> ApplyAsync(
            Guid distribuidoraId, string token, string requestedBy, CancellationToken ct = default)
        {
            Calls.Add(nameof(ApplyAsync));
            ApplyCalls.Add((distribuidoraId, token, requestedBy));
            return Task.FromResult(Apply(distribuidoraId, token, requestedBy));
        }

        public Task<PagedResult<FaturamentoPostingCorrection>> GetCorrectionsPageAsync(
            Guid distribuidoraId, int page, int pageSize, CancellationToken ct = default)
        {
            Calls.Add(nameof(GetCorrectionsPageAsync));
            CorrectionCalls.Add((distribuidoraId, page, pageSize));
            return Task.FromResult(Corrections(distribuidoraId, page, pageSize));
        }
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
                User = new AppUser { CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
                Roles = [],
                Claims = [],
                Permissions = GrantedPermissions.GetValueOrDefault(Token()) ?? [],
            });
    }

    private sealed record Harness(TestServer Server, InMemoryDistribuidoraRepository Distribuidoras, FakeRecalculationService Service)
        : IDisposable
    {
        public HttpClient Client(string? user)
        {
            var client = Server.CreateClient();
            if (user is not null) client.DefaultRequestHeaders.Add(TokenHeader, user);
            return client;
        }

        public void Dispose() => Server.Dispose();
    }

    private sealed record ProblemBody(string Code, string Message, InspectionRecalculationPreview? Detail);

    private static async Task<Harness> BuildAsync()
    {
        var distribuidoras = new InMemoryDistribuidoraRepository();
        var service = new FakeRecalculationService();

        var host = await new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddHttpContextAccessor();
                    services.AddSingleton(TimeProvider.System);
                    services.AddSingleton<IDistribuidoraRepository>(distribuidoras);
                    services.AddSingleton<IDistribuidoraLampWattageRepository>(new InMemoryDistribuidoraLampWattageRepository());
                    services.AddSingleton<IMunicipioRepository>(new NoOpMunicipioRepository());
                    services.AddSingleton<GeoAssets.IpBilling.GrantSync.IMunicipioGrantSyncQueue>(new RecordingMunicipioGrantSyncQueue());
                    services.AddSingleton<IInspectionRecalculationService>(service);
                    services.AddAuthentication("Test")
                        .AddScheme<AuthenticationSchemeOptions, NoOpAuthenticationHandler>("Test", _ => { });
                    services.AddAuthorization(options =>
                        options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
                    services.AddGeoPermissionPolicies();
                    services.AddScoped<IGeoAuthorizationService, TokenAuthorizationService>();
                });
                webHost.Configure(app =>
                {
                    app.Use(async (ctx, next) =>
                    {
                        if (ctx.Request.Headers.TryGetValue(TokenHeader, out var token))
                        {
                            ctx.User = new ClaimsPrincipal(new ClaimsIdentity(
                                [new Claim(ClaimTypes.NameIdentifier, token.ToString())], "TestScheme"));
                        }

                        await next();
                    });
                    app.UseRouting();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapIpBillingApi());
                });
            })
            .StartAsync();

        return new Harness(host.GetTestServer(), distribuidoras, service);
    }

    private static Uri U(string path) => new(path, UriKind.Relative);

    private static async Task<Distribuidora> SeedAsync(Harness harness, string? lampDetailRequiredFrom = null)
    {
        var distribuidora = new Distribuidora
        {
            OrganizationId = Guid.NewGuid(),
            Name = "Enel SP",
            LampDetailRequiredFrom = lampDetailRequiredFrom,
        };
        await harness.Distribuidoras.AddAsync(distribuidora);
        return distribuidora;
    }

    private static InspectionRecalculationItem Item(
        InspectionRecalculationOutcome? outcome = InspectionRecalculationOutcome.Applied, string? errorCode = null) => new(
        PostingId: Guid.NewGuid(),
        ServiceOrderId: "fis-1",
        MunicipioId: Guid.NewGuid(),
        Competencia: "2026-03",
        WasProvisional: true,
        OldKwh: 236.0965m,
        NewKwh: errorCode is null ? 404.6545m : null,
        DifferenceKwh: errorCode is null ? 168.558m : 0m,
        Outcome: errorCode is null ? outcome : null,
        OldWindow: null,
        NewWindow: errorCode is null ? new InspectionRetroactiveWindow(120, "2025-11") : null,
        StandardWattsPerPoint: 80m,
        SupersededByPostingId: null,
        ErrorCode: errorCode,
        ErrorMessage: errorCode is null ? null : "Lamp 'MV' at 400 W is not in the chart.");

    private static InspectionRecalculationPreview Preview(Guid distribuidoraId, string token, string? blockingError = null, params InspectionRecalculationItem[] items) =>
        new(distribuidoraId, token, items, blockingError);

    private static HttpRequestMessage Request(string method, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), U(path));
        if (method is "POST" or "PUT") request.Content = JsonContent.Create(new { token = "t", competencia = "2026-01" });
        return request;
    }

    // ── Authentication and permission boundary ────────────────────────────────

    public static TheoryData<string, string> LedgerRoutes => new()
    {
        { "POST", "/inspection-recalculation/preview" },
        { "POST", "/inspection-recalculation/apply" },
        { "GET", "/inspection-recalculation/corrections" },
    };

    [Theory]
    [MemberData(nameof(LedgerRoutes))]
    [InlineData("PUT", "/lamp-detail-required-from")]
    public async Task EveryRoute_NoAuthenticatedPrincipal_Returns401(string method, string route)
    {
        using var harness = await BuildAsync();
        using var client = harness.Client(user: null);
        using var request = Request(method, $"{Base}/{Guid.NewGuid()}{route}");

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        harness.Service.Calls.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(LedgerRoutes))]
    public async Task RecalculationRoutes_CallerWithoutLedgerManual_Returns403_WithoutCallingTheService(string method, string route)
    {
        using var harness = await BuildAsync();
        var distribuidora = await SeedAsync(harness);

        foreach (var user in new[] { NoPermissionUser, ReferenceUser })
        {
            using var client = harness.Client(user);
            using var request = Request(method, $"{Base}/{distribuidora.Id}{route}");

            var response = await client.SendAsync(request);

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{user} lacks ip-billing:ledger-manual");
        }

        harness.Service.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(NoPermissionUser)]
    [InlineData(LedgerUser)]
    public async Task PutLampDetailRequiredFrom_CallerWithoutReferenceManage_Returns403_AndChangesNothing(string user)
    {
        using var harness = await BuildAsync();
        var distribuidora = await SeedAsync(harness, lampDetailRequiredFrom: "2025-01");
        using var client = harness.Client(user);

        var response = await client.PutAsJsonAsync(U($"{Base}/{distribuidora.Id}/lamp-detail-required-from"), new { competencia = "2026-01" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await harness.Distribuidoras.GetByIdAsync(distribuidora.Id))!.LampDetailRequiredFrom.Should().Be("2025-01");
    }

    // ── Preview ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Preview_Returns200_WithThePreviewAsTheServiceComputedIt()
    {
        using var harness = await BuildAsync();
        var distribuidora = await SeedAsync(harness);
        var applied = Item();
        var failed = Item(errorCode: InspectionRecalculationService.LampNotInChart);
        harness.Service.Preview = id => Preview(id, "token-1", blockingError: null, applied, failed);
        using var client = harness.Client(LedgerUser);

        var response = await client.PostAsync(U($"{Base}/{distribuidora.Id}/inspection-recalculation/preview"), content: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = (await response.Content.ReadFromJsonAsync<InspectionRecalculationPreview>(WebJson))!;
        body.DistribuidoraId.Should().Be(distribuidora.Id);
        body.Token.Should().Be("token-1");
        body.BlockingError.Should().BeNull();
        body.HasErrors.Should().BeTrue();
        body.Items.Should().HaveCount(2);
        body.Items[0].Should().BeEquivalentTo(applied);
        body.Items[1].ErrorCode.Should().Be(InspectionRecalculationService.LampNotInChart);
        body.Items[1].NewKwh.Should().BeNull();
        harness.Service.Calls.Should().Equal(nameof(IInspectionRecalculationService.PreviewAsync));
    }

    [Fact]
    public async Task Preview_CarriesTheBlockingError()
    {
        using var harness = await BuildAsync();
        harness.Service.Preview = id => Preview(id, "token-2", InspectionRecalculationService.NoChart);
        using var client = harness.Client(LedgerUser);

        var response = await client.PostAsync(U($"{Base}/{Guid.NewGuid()}/inspection-recalculation/preview"), content: null);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("blockingError").GetString().Should().Be(InspectionRecalculationService.NoChart);
        doc.RootElement.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Preview_UnknownDistribuidora_Returns404()
    {
        using var harness = await BuildAsync();
        harness.Service.Preview = id => throw new KeyNotFoundException($"Distribuidora '{id}' not found.");
        using var client = harness.Client(LedgerUser);

        var response = await client.PostAsync(U($"{Base}/{Guid.NewGuid()}/inspection-recalculation/preview"), content: null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── Apply ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Apply_Returns200_WithTheRun_PassingTheTokenAndTheCallerAsRequestedBy()
    {
        using var harness = await BuildAsync();
        var distribuidora = await SeedAsync(harness);
        var runId = Guid.NewGuid();
        var appliedAt = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        var item = Item();
        harness.Service.Apply = (id, _, _) => new InspectionRecalculationRun(runId, id, appliedAt, [item]);
        using var client = harness.Client(LedgerUser);

        var response = await client.PostAsJsonAsync(
            U($"{Base}/{distribuidora.Id}/inspection-recalculation/apply"), new { token = "token-1" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var run = (await response.Content.ReadFromJsonAsync<InspectionRecalculationRun>(WebJson))!;
        run.RunId.Should().Be(runId);
        run.DistribuidoraId.Should().Be(distribuidora.Id);
        run.AppliedAt.Should().Be(appliedAt);
        run.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(item);
        harness.Service.ApplyCalls.Should().Equal((distribuidora.Id, "token-1", LedgerUser));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"token\":null}")]
    [InlineData("{\"token\":\"\"}")]
    [InlineData("{\"token\":\"   \"}")]
    public async Task Apply_WithoutAToken_Returns400_WithoutCallingTheService(string json)
    {
        using var harness = await BuildAsync();
        using var client = harness.Client(LedgerUser);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        var response = await client.PostAsync(U($"{Base}/{Guid.NewGuid()}/inspection-recalculation/apply"), content);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("token");
        harness.Service.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Apply_UnknownDistribuidora_Returns404()
    {
        using var harness = await BuildAsync();
        harness.Service.Apply = (id, _, _) => throw new KeyNotFoundException($"Distribuidora '{id}' not found.");
        using var client = harness.Client(LedgerUser);

        var response = await client.PostAsJsonAsync(
            U($"{Base}/{Guid.NewGuid()}/inspection-recalculation/apply"), new { token = "token-1" });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Apply_Stale_Returns409_RecalculationStale_WithTheCurrentPreview()
    {
        using var harness = await BuildAsync();
        var distribuidoraId = Guid.NewGuid();
        var current = Preview(distribuidoraId, "token-now", blockingError: null, Item());
        harness.Service.Apply = (_, _, _) => throw new InspectionRecalculationStaleException(current);
        using var client = harness.Client(LedgerUser);

        var response = await client.PostAsJsonAsync(
            U($"{Base}/{distribuidoraId}/inspection-recalculation/apply"), new { token = "token-then" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = (await response.Content.ReadFromJsonAsync<ProblemBody>(WebJson))!;
        problem.Code.Should().Be("recalculation.stale");
        problem.Message.Should().Be(new InspectionRecalculationStaleException(current).Message);
        problem.Detail!.Token.Should().Be("token-now");
        problem.Detail.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(current.Items[0]);
    }

    [Fact]
    public async Task Apply_Blocked_Returns422_RecalculationBlocked_WithThePreviewAndItsErrors()
    {
        using var harness = await BuildAsync();
        var distribuidoraId = Guid.NewGuid();
        var preview = Preview(distribuidoraId, "token-1", blockingError: null, Item(errorCode: InspectionRecalculationService.LinesNotFound));
        harness.Service.Apply = (_, _, _) => throw new InspectionRecalculationBlockedException(preview);
        using var client = harness.Client(LedgerUser);

        var response = await client.PostAsJsonAsync(
            U($"{Base}/{distribuidoraId}/inspection-recalculation/apply"), new { token = "token-1" });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var problem = (await response.Content.ReadFromJsonAsync<ProblemBody>(WebJson))!;
        problem.Code.Should().Be("recalculation.blocked");
        problem.Message.Should().NotBeNullOrWhiteSpace();
        problem.Detail!.HasErrors.Should().BeTrue();
        problem.Detail.Items.Single().ErrorCode.Should().Be(InspectionRecalculationService.LinesNotFound);
    }

    // ── Corrections ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Corrections_ReturnThePageEnvelope_WithTheServicesRows()
    {
        using var harness = await BuildAsync();
        var distribuidoraId = Guid.NewGuid();
        var correction = new FaturamentoPostingCorrection
        {
            RunId = Guid.NewGuid(),
            DistribuidoraId = distribuidoraId,
            PostingId = Guid.NewGuid(),
            ServiceOrderId = "fis-1",
            MunicipioId = Guid.NewGuid(),
            Competencia = "2026-03",
            Outcome = InspectionRecalculationOutcome.Superseded,
            OldKwh = 10m,
            NewKwh = 12.5m,
            RequestedBy = LedgerUser,
            AppliedAt = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero),
        };
        harness.Service.Corrections = (_, _, _) => new PagedResult<FaturamentoPostingCorrection> { Items = [correction], TotalCount = 7 };
        using var client = harness.Client(LedgerUser);

        var response = await client.GetAsync(U($"{Base}/{distribuidoraId}/inspection-recalculation/corrections?page=2&pageSize=3"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        root.GetProperty("totalCount").GetInt32().Should().Be(7);
        root.GetProperty("page").GetInt32().Should().Be(2);
        root.GetProperty("pageSize").GetInt32().Should().Be(3);
        root.GetProperty("items").Deserialize<List<FaturamentoPostingCorrection>>(WebJson)!
            .Should().ContainSingle().Which.Should().BeEquivalentTo(correction);
        harness.Service.CorrectionCalls.Should().Equal((distribuidoraId, 2, 3));
    }

    [Theory]
    [InlineData("", 1, IpBillingDistribuidoraRestApiExtensions.DefaultPageSize)]
    [InlineData("?pageSize=5000", 1, IpBillingDistribuidoraRestApiExtensions.MaxPageSize)]
    [InlineData("?page=4", 4, IpBillingDistribuidoraRestApiExtensions.DefaultPageSize)]
    public async Task Corrections_ApplyTheDefaultPagingAndTheCap(string query, int expectedPage, int expectedPageSize)
    {
        using var harness = await BuildAsync();
        var distribuidoraId = Guid.NewGuid();
        using var client = harness.Client(LedgerUser);

        var response = await client.GetAsync(U($"{Base}/{distribuidoraId}/inspection-recalculation/corrections{query}"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        harness.Service.CorrectionCalls.Should().Equal((distribuidoraId, expectedPage, expectedPageSize));
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=0")]
    [InlineData("page=-1&pageSize=10")]
    public async Task Corrections_PageOrPageSizeBelowOne_Returns400_WithoutCallingTheService(string query)
    {
        using var harness = await BuildAsync();
        using var client = harness.Client(LedgerUser);

        var response = await client.GetAsync(U($"{Base}/{Guid.NewGuid()}/inspection-recalculation/corrections?{query}"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("pageSize");
        harness.Service.Calls.Should().BeEmpty();
    }

    // ── Lamp detail required from ─────────────────────────────────────────────

    [Theory]
    [InlineData("2026-01", "2026-01")]
    [InlineData(" 2026-07 ", "2026-07")]
    public async Task PutLampDetailRequiredFrom_ValidCompetencia_Returns204_AndStoresIt(string sent, string stored)
    {
        using var harness = await BuildAsync();
        var distribuidora = await SeedAsync(harness);
        using var client = harness.Client(ReferenceUser);

        var response = await client.PutAsJsonAsync(U($"{Base}/{distribuidora.Id}/lamp-detail-required-from"), new { competencia = sent });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await harness.Distribuidoras.GetByIdAsync(distribuidora.Id))!.LampDetailRequiredFrom.Should().Be(stored);
    }

    [Theory]
    [InlineData("{\"competencia\":null}")]
    [InlineData("{\"competencia\":\"\"}")]
    [InlineData("{\"competencia\":\"   \"}")]
    [InlineData("{}")]
    public async Task PutLampDetailRequiredFrom_NullOrBlank_Returns204_AndClearsIt(string json)
    {
        using var harness = await BuildAsync();
        var distribuidora = await SeedAsync(harness, lampDetailRequiredFrom: "2025-01");
        using var client = harness.Client(ReferenceUser);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        var response = await client.PutAsync(U($"{Base}/{distribuidora.Id}/lamp-detail-required-from"), content);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await harness.Distribuidoras.GetByIdAsync(distribuidora.Id))!.LampDetailRequiredFrom.Should().BeNull();
    }

    [Theory]
    [InlineData("2026-13")]
    [InlineData("2026-00")]
    [InlineData("202601")]
    [InlineData("26-01")]
    [InlineData("2026-1")]
    [InlineData("2026-01-01")]
    [InlineData("jan/2026")]
    public async Task PutLampDetailRequiredFrom_InvalidCompetencia_Returns400_AndChangesNothing(string competencia)
    {
        using var harness = await BuildAsync();
        var distribuidora = await SeedAsync(harness, lampDetailRequiredFrom: "2025-01");
        using var client = harness.Client(ReferenceUser);

        var response = await client.PutAsJsonAsync(U($"{Base}/{distribuidora.Id}/lamp-detail-required-from"), new { competencia });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("yyyy-MM");
        (await harness.Distribuidoras.GetByIdAsync(distribuidora.Id))!.LampDetailRequiredFrom.Should().Be("2025-01");
    }

    [Fact]
    public async Task PutLampDetailRequiredFrom_UnknownDistribuidora_Returns404()
    {
        using var harness = await BuildAsync();
        using var client = harness.Client(ReferenceUser);

        var response = await client.PutAsJsonAsync(U($"{Base}/{Guid.NewGuid()}/lamp-detail-required-from"), new { competencia = "2026-01" });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
