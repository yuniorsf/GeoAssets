using System.Net;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Classification;
using GeoAssets.Core.Providers;
using GeoAssets.Shared.Services.LayerStyle;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.LayerStyle;

/// <summary>
/// XD01-506 — <see cref="RestAttributeClassificationClient"/> over a fake handler: <c>POST {base}asset-types/{id}/classify</c>
/// through the <c>GeoAssetsServer</c> client, <c>X-Tenant-Domain</c> only for a silo, the server's classes read back, its
/// <c>classification.*</c> codes (else the HTTP status) mapped to a failure, an unreachable server reported, cancellation thrown.
/// </summary>
public sealed class RestAttributeClassificationClientTests : IDisposable
{
    private static readonly Uri Base = new("https://gw.example/api/geoassets/");
    private static readonly Guid TypeId = Guid.Parse("6f1c2b8e-0000-4000-8000-000000000001");
    private static readonly AttributeClassificationRequest Request = new("material", AttributeClassificationMethod.UniqueValues, MaxCategories: 5);

    private readonly RecordingHttpHandler _handler = new();
    private readonly RecordingHttpClientFactory _factory;
    private readonly RestAttributeClassificationClient _sut;

    public RestAttributeClassificationClientTests()
    {
        _factory = new RecordingHttpClientFactory(_handler);
        _sut = new RestAttributeClassificationClient(_factory);
    }

    public void Dispose() => _handler.Dispose();

    private const string ClassesJson = """
        {"assetTypeId":"6f1c2b8e-0000-4000-8000-000000000001","field":"material","method":"uniqueValues","totalCount":9,
         "truncated":true,"classes":[{"value":"wood","min":null,"max":null,"count":6},{"value":"steel","count":3}]}
        """;

    private static string Problem(string? code, string? detail = "why") =>
        JsonSerializer.Serialize(new Dictionary<string, string?>(StringComparer.Ordinal) { ["code"] = code, ["detail"] = detail });

    // ── Route and headers ────────────────────────────────────────────────────

    [Theory]
    [InlineData("https://gw.example/api/geoassets/")]
    [InlineData("https://gw.example/api/geoassets")]
    public void RouteFor_IsUnderTheBaseAddress_WithOrWithoutItsSlash(string baseAddress)
    {
        RestAttributeClassificationClient.RouteFor(new Uri(baseAddress), TypeId).AbsoluteUri
            .Should().Be("https://gw.example/api/geoassets/asset-types/6f1c2b8e-0000-4000-8000-000000000001/classify");
    }

    [Fact]
    public void RouteFor_NullBase_Throws()
    {
        var act = () => RestAttributeClassificationClient.RouteFor(null!, TypeId);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task ClassifyAsync_PostsTheRequest_ThroughTheTokenCarryingClient_WithoutATenantHeaderForTheKernel()
    {
        _handler.Respond = _ => RecordingHttpHandler.Json(ClassesJson);

        await _sut.ClassifyAsync(Base, null, TypeId, Request, CancellationToken.None);

        _factory.Names.Should().Equal(RestAttributeClassificationClient.HttpClientName);
        RestAttributeClassificationClient.HttpClientName.Should().Be("GeoAssetsServer");
        var sent = _handler.Requests.Should().ContainSingle().Subject;
        sent.Method.Should().Be(HttpMethod.Post);
        sent.Uri.Should().Be(RestAttributeClassificationClient.RouteFor(Base, TypeId));
        sent.Headers.Should().NotContainKey(TenantDomain.Header);
        using var body = JsonDocument.Parse(sent.Body!);
        body.RootElement.GetProperty("field").GetString().Should().Be("material");
        body.RootElement.GetProperty("method").GetString().Should().Be("uniqueValues");
        body.RootElement.GetProperty("maxCategories").GetInt32().Should().Be(5);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ClassifyAsync_BlankTenant_SendsNoTenantHeader(string tenant)
    {
        _handler.Respond = _ => RecordingHttpHandler.Json(ClassesJson);

        await _sut.ClassifyAsync(Base, tenant, TypeId, Request, CancellationToken.None);

        _handler.Requests.Single().Headers.Should().NotContainKey(TenantDomain.Header);
    }

    [Fact]
    public async Task ClassifyAsync_ASilo_SendsItsTenantHeader_Trimmed()
    {
        _handler.Respond = _ => RecordingHttpHandler.Json(ClassesJson);

        await _sut.ClassifyAsync(Base, " coelba.local ", TypeId, Request, CancellationToken.None);

        _handler.Requests.Single().Headers[TenantDomain.Header].Should().Be("coelba.local");
    }

    // ── Answers ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task ClassifyAsync_Success_ReadsTheClasses()
    {
        _handler.Respond = _ => RecordingHttpHandler.Json(ClassesJson);

        var outcome = await _sut.ClassifyAsync(Base, null, TypeId, Request, CancellationToken.None);

        outcome.Failure.Should().BeNull();
        var classification = outcome.Classification!;
        classification.Field.Should().Be("material");
        classification.Method.Should().Be(AttributeClassificationMethod.UniqueValues);
        classification.TotalCount.Should().Be(9);
        classification.Truncated.Should().BeTrue();
        classification.Classes.Should().Equal(AttributeClass.Category("wood", 6), AttributeClass.Category("steel", 3));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{not json")]
    public async Task ClassifyAsync_AnUnreadableSuccess_IsFailed(string body)
    {
        _handler.Respond = _ => RecordingHttpHandler.Json(body);

        var outcome = await _sut.ClassifyAsync(Base, null, TypeId, Request, CancellationToken.None);

        outcome.Classification.Should().BeNull();
        outcome.Failure.Should().Be(AttributeClassificationFailure.Failed);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "classification.invalid-request", AttributeClassificationFailure.InvalidRequest)]
    [InlineData(HttpStatusCode.BadRequest, "classification.non-numeric", AttributeClassificationFailure.NonNumeric)]
    [InlineData(HttpStatusCode.NotImplemented, "classification.unavailable", AttributeClassificationFailure.Unavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout, "classification.timeout", AttributeClassificationFailure.Timeout)]
    [InlineData(HttpStatusCode.BadRequest, "something.else", AttributeClassificationFailure.Failed)]
    [InlineData(HttpStatusCode.InternalServerError, "classification.non-numeric", AttributeClassificationFailure.NonNumeric)]
    [InlineData(HttpStatusCode.NotImplemented, null, AttributeClassificationFailure.Unavailable)]
    [InlineData(HttpStatusCode.NotFound, null, AttributeClassificationFailure.Unavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout, null, AttributeClassificationFailure.Timeout)]
    [InlineData(HttpStatusCode.Forbidden, null, AttributeClassificationFailure.Failed)]
    public async Task ClassifyAsync_AProblem_IsMappedByItsCode_ElseItsStatus(
        HttpStatusCode status, string? code, AttributeClassificationFailure expected)
    {
        _handler.Respond = _ => RecordingHttpHandler.Json(Problem(code), status);

        var outcome = await _sut.ClassifyAsync(Base, null, TypeId, Request, CancellationToken.None);

        outcome.Classification.Should().BeNull();
        outcome.Failure.Should().Be(expected);
        outcome.Detail.Should().Be("why");
    }

    [Theory]
    [InlineData(HttpStatusCode.NotImplemented, "", AttributeClassificationFailure.Unavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout, "<html>gateway</html>", AttributeClassificationFailure.Timeout)]
    [InlineData(HttpStatusCode.BadGateway, "[1,2]", AttributeClassificationFailure.Failed)]
    [InlineData(HttpStatusCode.BadRequest, "{\"code\":42,\"detail\":7}", AttributeClassificationFailure.Failed)]
    public async Task ClassifyAsync_AProblemWithoutAReadableBody_IsMappedByItsStatus(
        HttpStatusCode status, string body, AttributeClassificationFailure expected)
    {
        _handler.Respond = _ => RecordingHttpHandler.Json(body, status);

        var outcome = await _sut.ClassifyAsync(Base, null, TypeId, Request, CancellationToken.None);

        outcome.Failure.Should().Be(expected);
        outcome.Detail.Should().BeNull();
    }

    [Fact]
    public async Task ClassifyAsync_AnUnreachableServer_IsUnreachable_NeverThrown()
    {
        _handler.Respond = _ => throw new HttpRequestException("connection refused");

        var outcome = await _sut.ClassifyAsync(Base, null, TypeId, Request, CancellationToken.None);

        outcome.Failure.Should().Be(AttributeClassificationFailure.Unreachable);
        outcome.Detail.Should().Be("connection refused");
    }

    [Fact]
    public async Task ClassifyAsync_TheHttpClientsOwnTimeout_IsTimeout_NeverThrown()
    {
        _handler.Respond = _ => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout");

        var outcome = await _sut.ClassifyAsync(Base, null, TypeId, Request, CancellationToken.None);

        outcome.Failure.Should().Be(AttributeClassificationFailure.Timeout);
        outcome.Classification.Should().BeNull();
    }

    [Fact]
    public async Task ClassifyAsync_Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => _sut.ClassifyAsync(Base, null, TypeId, Request, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ClassifyAsync_NullArguments_Throw()
    {
        await FluentActions.Awaiting(() => _sut.ClassifyAsync(null!, null, TypeId, Request, CancellationToken.None)).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => _sut.ClassifyAsync(Base, null, TypeId, null!, CancellationToken.None)).Should().ThrowAsync<ArgumentNullException>();
        _handler.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("classification.invalid-request", 500, AttributeClassificationFailure.InvalidRequest)]
    [InlineData("classification.non-numeric", 400, AttributeClassificationFailure.NonNumeric)]
    [InlineData("classification.unavailable", 400, AttributeClassificationFailure.Unavailable)]
    [InlineData("classification.timeout", 400, AttributeClassificationFailure.Timeout)]
    [InlineData(null, 501, AttributeClassificationFailure.Unavailable)]
    [InlineData(null, 404, AttributeClassificationFailure.Unavailable)]
    [InlineData(null, 504, AttributeClassificationFailure.Timeout)]
    [InlineData(null, 500, AttributeClassificationFailure.Failed)]
    [InlineData("CLASSIFICATION.TIMEOUT", 400, AttributeClassificationFailure.Failed)]
    public void FailureOf_CodeFirst_ThenStatus(string? code, int status, AttributeClassificationFailure expected)
    {
        RestAttributeClassificationClient.FailureOf(code, status).Should().Be(expected);
    }
}
