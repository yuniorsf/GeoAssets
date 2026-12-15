using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Fiscalizacao;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Oficio;
using GeoAssets.IpBilling.Repositories;
using GeoAssets.IpBilling.Server;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace GeoAssets.Server.Tests;

/// <summary>
/// XD01-320: when a Fiscalização/Ofício service refuses an order for lacking lamp detail
/// (<see cref="InspectionLampDetailRequiredException"/>), <c>/upload</c> answers 400 with one row error per line in
/// the parse-error shape (<c>{ message, errors: [{ rowNumber, column, message }] }</c>) and <c>/validate</c> answers
/// 422 <c>lamp-detail-required</c> (<c>LampDetailRequiredProblem</c>). XD01-689: on the same authenticated host,
/// <c>GET /oficio/{orderId}/header</c> answers the service's header view, 404 without one, and 401 to an anonymous caller.
/// </summary>
public sealed class IpBillingInspectionLampDetailRoutingTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static readonly string?[] Header =
        ["Código de Instalação", "Grupo de Operação", "Quantidade", "Tipo de Lâmpada", "Potência (W)"];

    private static readonly InspectionLampDetailRequiredException AtUpload = new(
        "2026-03", "2026-01",
        [new InspectionLampDetailMissing(2, "INST-001", "1"), new InspectionLampDetailMissing(4, "INST-003", "2")]);

    private static readonly InspectionLampDetailRequiredException AtValidation = new(
        "2026-03", "2026-01",
        [new InspectionLampDetailMissing(null, "INST-001", "1"), new InspectionLampDetailMissing(null, "INST-003", "2")]);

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

    private sealed class StubWorkbookReader(IReadOnlyList<IReadOnlyList<string?>> rows) : IWorkbookReader
    {
        public IReadOnlyList<IReadOnlyList<string?>> ReadRows(Stream workbookStream, string? worksheetName = null) => rows;
    }

    /// <summary>Throws the given exception from upload and validation; nothing else is expected.</summary>
    private sealed class RefusingFiscalizacaoService(Exception onUpload, Exception onValidate) : IFiscalizacaoCalculationService
    {
        public int UploadedRows { get; private set; } = -1;

        public Task<int> UploadAsync(string serviceOrderId, IReadOnlyList<FiscalizacaoWorkbookRow> rows, CancellationToken ct = default)
        {
            UploadedRows = rows.Count;
            return Task.FromException<int>(onUpload);
        }

        public Task<FiscalizacaoCalculationResult> CalculateAsync(
            string serviceOrderId, IReadOnlyList<FiscalizacaoWorkbookRow> rows, string? performedBy = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<FiscalizacaoCalculationResult> CalculateStoredAsync(string serviceOrderId, string? performedBy = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<FiscalizacaoValidationResult> ValidateAsync(string serviceOrderId, string? performedBy = null, CancellationToken ct = default) =>
            Task.FromException<FiscalizacaoValidationResult>(onValidate);
    }

    private sealed class RefusingOficioService(Exception onUpload, Exception onValidate) : IOficioCalculationService
    {
        public int UploadedRows { get; private set; } = -1;

        public Task<int> UploadAsync(
            string serviceOrderId, string? numeroPrefeitura, IReadOnlyList<OficioWorkbookRow> rows, CancellationToken ct = default)
        {
            UploadedRows = rows.Count;
            return Task.FromException<int>(onUpload);
        }

        public Task<OficioCalculationResult> CalculateAsync(
            string serviceOrderId, IReadOnlyList<OficioWorkbookRow> rows, string? performedBy = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<OficioCalculationResult> CalculateStoredAsync(string serviceOrderId, string? performedBy = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<OficioValidationResult> ValidateAsync(string serviceOrderId, string? performedBy = null, CancellationToken ct = default) =>
            Task.FromException<OficioValidationResult>(onValidate);

        public Task SupersedeAsync(string serviceOrderId, string? performedBy = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        /// <summary>XD01-689: what <see cref="GetHeaderAsync"/> answers — null (no header) unless a test sets it.</summary>
        public OficioHeaderView? StoredHeader { get; set; }

        /// <summary>The order ids whose header was read, in order.</summary>
        public List<string> HeaderReads { get; } = [];

        public Task<OficioHeaderView?> GetHeaderAsync(string serviceOrderId, CancellationToken ct = default)
        {
            HeaderReads.Add(serviceOrderId);
            return Task.FromResult(StoredHeader);
        }
    }

    private sealed record RowErrorBody(int RowNumber, string Column, string Message);

    private sealed record UploadErrorBody(string Message, List<RowErrorBody> Errors);

    private sealed record MissingBody(int? RowNumber, string CodigoInstalacao, string OperationGroup);

    private sealed record LampDetailProblemBody(string Code, string Message, string RequiredFrom, List<MissingBody> Missing);

    private sealed record Harness(TestServer Server, RefusingFiscalizacaoService Fiscalizacao, RefusingOficioService Oficio) : IDisposable
    {
        public HttpClient Client()
        {
            var client = Server.CreateClient();
            client.DefaultRequestHeaders.Add("X-Test-Authenticated", "1");
            return client;
        }

        public void Dispose() => Server.Dispose();
    }

    private static async Task<Harness> BuildAsync(Exception onUpload, Exception onValidate)
    {
        var fiscalizacao = new RefusingFiscalizacaoService(onUpload, onValidate);
        var oficio = new RefusingOficioService(onUpload, onValidate);
        IReadOnlyList<IReadOnlyList<string?>> rows =
        [
            Header,
            new string?[] { "INST-001", "1", "10", null, null },
            new string?[] { "INST-002", "1", "4", "VS", "100" },
            new string?[] { "INST-003", "2", "3", null, null },
        ];

        var host = await new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddSingleton(TimeProvider.System);
                    services.AddSingleton<IDistribuidoraRepository>(new InMemoryDistribuidoraRepository());
                    services.AddSingleton<IDistribuidoraLampWattageRepository>(new InMemoryDistribuidoraLampWattageRepository());
                    services.AddSingleton<IMunicipioRepository>(new NoOpMunicipioRepository());
                    services.AddSingleton<GeoAssets.IpBilling.GrantSync.IMunicipioGrantSyncQueue>(new RecordingMunicipioGrantSyncQueue());
                    services.AddSingleton<IWorkbookReader>(new StubWorkbookReader(rows));
                    services.AddSingleton<IFiscalizacaoCalculationService>(fiscalizacao);
                    services.AddSingleton<IOficioCalculationService>(oficio);
                    services.AddAuthentication("Test")
                        .AddScheme<AuthenticationSchemeOptions, NoOpAuthenticationHandler>("Test", _ => { });
                    services.AddAuthorization(options =>
                        options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
                });
                webHost.Configure(app =>
                {
                    app.Use(async (ctx, next) =>
                    {
                        if (ctx.Request.Headers.ContainsKey("X-Test-Authenticated"))
                            ctx.User = new ClaimsPrincipal(new ClaimsIdentity(
                                [new Claim(ClaimTypes.NameIdentifier, "test-user")], "TestScheme"));
                        await next();
                    });
                    app.UseRouting();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapIpBillingApi());
                });
            })
            .StartAsync();

        return new Harness(host.GetTestServer(), fiscalizacao, oficio);
    }

    private static Uri U(string path) => new(path, UriKind.Relative);

    private static string UploadPath(string route) => string.Equals(route, "oficio", StringComparison.Ordinal)
        ? "/api/ip-billing/oficio/order-1/upload?numeroPrefeitura=OF-2026-320"
        : "/api/ip-billing/fiscalizacao/order-1/upload";

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string route)
    {
        using var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent([0x01, 0x02]), "file", $"{route}.xlsx");
        return await client.PostAsync(U(UploadPath(route)), content);
    }

    [Theory]
    [InlineData("fiscalizacao")]
    [InlineData("oficio")]
    public async Task Upload_LampDetailRequired_Returns400_WithOneLampTypeRowErrorPerMissingLine(string route)
    {
        using var harness = await BuildAsync(AtUpload, new InvalidOperationException("not expected"));
        using var client = harness.Client();

        var response = await UploadAsync(client, route);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = (await response.Content.ReadFromJsonAsync<UploadErrorBody>(WebJson))!;
        body.Message.Should().Be(AtUpload.Message);
        body.Errors.Select(e => (e.RowNumber, e.Column)).Should().Equal((2, "Tipo de Lâmpada"), (4, "Tipo de Lâmpada"));
        body.Errors.Should().OnlyContain(e => e.Message.Contains("2026-01", StringComparison.Ordinal));
        (string.Equals(route, "oficio", StringComparison.Ordinal) ? harness.Oficio.UploadedRows : harness.Fiscalizacao.UploadedRows)
            .Should().Be(3, "the parsed rows reach the service, which refuses them");
    }

    [Theory]
    [InlineData("fiscalizacao")]
    [InlineData("oficio")]
    public async Task Upload_LampDetailRequired_ALineWithoutARowNumber_IsReportedAtRowZero(string route)
    {
        using var harness = await BuildAsync(AtValidation, new InvalidOperationException("not expected"));
        using var client = harness.Client();

        var response = await UploadAsync(client, route);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = (await response.Content.ReadFromJsonAsync<UploadErrorBody>(WebJson))!;
        body.Errors.Select(e => e.RowNumber).Should().Equal(0, 0);
    }

    [Theory]
    [InlineData("fiscalizacao")]
    [InlineData("oficio")]
    public async Task Validate_LampDetailRequired_Returns422_LampDetailRequired_NamingTheLines(string route)
    {
        using var harness = await BuildAsync(new InvalidOperationException("not expected"), AtValidation);
        using var client = harness.Client();

        var response = await client.PostAsJsonAsync(U($"/api/ip-billing/{route}/order-1/validate"), new { performedBy = "auditor" });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var problem = (await response.Content.ReadFromJsonAsync<LampDetailProblemBody>(WebJson))!;
        problem.Code.Should().Be("lamp-detail-required");
        problem.Message.Should().Be(AtValidation.Message);
        problem.RequiredFrom.Should().Be("2026-01");
        problem.Missing.Should().Equal(new MissingBody(null, "INST-001", "1"), new MissingBody(null, "INST-003", "2"));
    }

    // ── XD01-689: GET /oficio/{orderId}/header ───────────────────────────────

    private static readonly OficioHeaderView StoredView = new(
        "order-1", new Guid("6f1d2c3b-4a59-4687-9a0b-1c2d3e4f5a6b"), "2026-03", "OF-2026-689", IsValidated: false);

    private sealed record HeaderBody(string ServiceOrderId, Guid MunicipioId, string Competencia, string? NumeroPrefeitura, bool IsValidated);

    private sealed record MessageBody(string Message);

    [Fact]
    public async Task OficioHeader_WithoutAnAuthenticatedCaller_Returns401_AndReadsNothing()
    {
        using var harness = await BuildAsync(new InvalidOperationException("not expected"), new InvalidOperationException("not expected"));
        harness.Oficio.StoredHeader = StoredView;
        using var anonymous = harness.Server.CreateClient();

        var response = await anonymous.GetAsync(U("/api/ip-billing/oficio/order-1/header"));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the route falls under the host's fallback policy, like its siblings");
        harness.Oficio.HeaderReads.Should().BeEmpty();
    }

    [Fact]
    public async Task OficioHeader_AuthenticatedCaller_Returns200_WithTheStoredHeaderInCamelCase()
    {
        using var harness = await BuildAsync(new InvalidOperationException("not expected"), new InvalidOperationException("not expected"));
        harness.Oficio.StoredHeader = StoredView;
        using var client = harness.Client();

        var response = await client.GetAsync(U("/api/ip-billing/oficio/order-1/header"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await response.Content.ReadAsStringAsync();
        json.Should().Contain("\"numeroPrefeitura\":\"OF-2026-689\"").And.Contain("\"serviceOrderId\":\"order-1\"");
        var body = JsonSerializer.Deserialize<HeaderBody>(json, WebJson)!;
        body.Should().Be(new HeaderBody("order-1", StoredView.MunicipioId, "2026-03", "OF-2026-689", false));
        harness.Oficio.HeaderReads.Should().Equal("order-1");
    }

    [Fact]
    public async Task OficioHeader_NoHeaderForTheCaller_Returns404_WithAMessage()
    {
        using var harness = await BuildAsync(new InvalidOperationException("not expected"), new InvalidOperationException("not expected"));
        using var client = harness.Client();

        var response = await client.GetAsync(U("/api/ip-billing/oficio/order-1/header"));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadFromJsonAsync<MessageBody>(WebJson))!.Message.Should().NotBeNullOrWhiteSpace();
        harness.Oficio.HeaderReads.Should().Equal("order-1");
    }

    [Fact]
    public void LampDetailRequiredProblem_From_CopiesTheException()
    {
        var problem = LampDetailRequiredProblem.From(AtUpload);

        problem.Code.Should().Be("lamp-detail-required");
        problem.Message.Should().Be(AtUpload.Message);
        problem.RequiredFrom.Should().Be("2026-01");
        problem.Missing.Should().BeSameAs(AtUpload.Missing);
        FluentActions.Invoking(() => LampDetailRequiredProblem.From(null!)).Should().Throw<ArgumentNullException>();
    }
}
