using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Recalculation;
using GeoAssets.Web.Services.IpBilling.Rest;
using GeoAssets.Web.Tests.Identity;
using Xunit;

namespace GeoAssets.Web.Tests.IpBilling;

/// <summary>
/// REST contract of <see cref="InspectionRecalculationRestClient"/> (XD01-320): the routes, verbs and bodies it
/// sends, and how it reads the answers — 409 → <see cref="InspectionRecalculationStaleException"/> carrying the
/// current preview, 422 → <see cref="InspectionRecalculationBlockedException"/> carrying the preview, anything else
/// through the IP-billing clients' usual error handling.
/// </summary>
public class InspectionRecalculationRestClientTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly Guid DistribuidoraId = new("d0d0d0d0-0000-4000-8000-000000000320");

    private static InspectionRecalculationRestClient Sut(FakeHttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://test/api/ip-billing/") });

    private static HttpResponseMessage Json<T>(T body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(body, options: Web) };

    private static InspectionRecalculationItem Item(string? errorCode = null) => new(
        PostingId: Guid.NewGuid(),
        ServiceOrderId: "fis-1",
        MunicipioId: Guid.NewGuid(),
        Competencia: "2026-03",
        WasProvisional: true,
        OldKwh: 236.0965m,
        NewKwh: errorCode is null ? 404.6545m : null,
        DifferenceKwh: errorCode is null ? 168.558m : 0m,
        Outcome: errorCode is null ? InspectionRecalculationOutcome.Applied : null,
        OldWindow: new InspectionRetroactiveWindow(90, "2025-12"),
        NewWindow: errorCode is null ? new InspectionRetroactiveWindow(120, "2025-11") : null,
        StandardWattsPerPoint: 80m,
        SupersededByPostingId: null,
        ErrorCode: errorCode,
        ErrorMessage: errorCode is null ? null : "boom");

    private static InspectionRecalculationPreview Preview(string token, string? blockingError = null, params InspectionRecalculationItem[] items) =>
        new(DistribuidoraId, token, items, blockingError);

    // ── Preview ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task PreviewAsync_PostsToThePreviewRoute_AndReadsThePreview()
    {
        var item = Item();
        var handler = new FakeHttpMessageHandler(_ => Json(Preview("token-1", null, item)));

        var preview = await Sut(handler).PreviewAsync(DistribuidoraId);

        var request = handler.Requests.Single();
        request.Method.Should().Be(HttpMethod.Post);
        request.RequestUri!.AbsolutePath.Should().Be($"/api/ip-billing/distribuidoras/{DistribuidoraId}/inspection-recalculation/preview");
        preview.Token.Should().Be("token-1");
        preview.DistribuidoraId.Should().Be(DistribuidoraId);
        preview.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(item);
    }

    [Fact]
    public Task PreviewAsync_NotFound_Throws()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        return Sut(handler).Invoking(s => s.PreviewAsync(DistribuidoraId)).Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public Task PreviewAsync_ForbiddenWithAMessage_ThrowsWithTheServersMessage()
    {
        var handler = new FakeHttpMessageHandler(_ => Json(new { message = "not allowed" }, HttpStatusCode.Forbidden));

        return Sut(handler).Invoking(s => s.PreviewAsync(DistribuidoraId))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("not allowed");
    }

    // ── Apply ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ApplyAsync_PostsTheToken_AndReadsTheRun()
    {
        var runId = Guid.NewGuid();
        var appliedAt = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        var item = Item();
        var handler = new FakeHttpMessageHandler(_ => Json(new InspectionRecalculationRun(runId, DistribuidoraId, appliedAt, [item])));

        var run = await Sut(handler).ApplyAsync(DistribuidoraId, "token-1");

        var request = handler.Requests.Single();
        request.Method.Should().Be(HttpMethod.Post);
        request.RequestUri!.AbsolutePath.Should().Be($"/api/ip-billing/distribuidoras/{DistribuidoraId}/inspection-recalculation/apply");
        (await request.Content!.ReadAsStringAsync()).Should().Be("{\"token\":\"token-1\"}");
        run.RunId.Should().Be(runId);
        run.AppliedAt.Should().Be(appliedAt);
        run.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(item);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ApplyAsync_BlankToken_Throws_WithoutCallingTheServer(string token)
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));

        await Sut(handler).Invoking(s => s.ApplyAsync(DistribuidoraId, token)).Should().ThrowAsync<ArgumentException>();
        await Sut(handler).Invoking(s => s.ApplyAsync(DistribuidoraId, null!)).Should().ThrowAsync<ArgumentNullException>();
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_Conflict_ThrowsStale_WithTheCurrentPreview()
    {
        var current = Preview("token-now", null, Item());
        var handler = new FakeHttpMessageHandler(_ =>
            Json(new { code = "recalculation.stale", message = "changed", detail = current }, HttpStatusCode.Conflict));

        var thrown = await Sut(handler).Invoking(s => s.ApplyAsync(DistribuidoraId, "token-then"))
            .Should().ThrowAsync<InspectionRecalculationStaleException>();

        thrown.Which.Current!.Token.Should().Be("token-now");
        thrown.Which.Current.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(current.Items[0]);
    }

    [Fact]
    public async Task ApplyAsync_UnprocessableEntity_ThrowsBlocked_WithThePreviewAndItsErrors()
    {
        var preview = Preview("token-1", InspectionRecalculationService.NoChart, Item(InspectionRecalculationService.LampNotInChart));
        var handler = new FakeHttpMessageHandler(_ =>
            Json(new { code = "recalculation.blocked", message = "has errors", detail = preview }, HttpStatusCode.UnprocessableEntity));

        var thrown = await Sut(handler).Invoking(s => s.ApplyAsync(DistribuidoraId, "token-1"))
            .Should().ThrowAsync<InspectionRecalculationBlockedException>();

        thrown.Which.Preview!.BlockingError.Should().Be(InspectionRecalculationService.NoChart);
        thrown.Which.Preview.HasErrors.Should().BeTrue();
        thrown.Which.Preview.Items.Single().ErrorCode.Should().Be(InspectionRecalculationService.LampNotInChart);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public Task ApplyAsync_ConflictOrUnprocessableWithoutADetail_ThrowsWithTheServersMessage(HttpStatusCode status)
    {
        var handler = new FakeHttpMessageHandler(_ => Json(new { code = "other", message = "something else" }, status));

        return Sut(handler).Invoking(s => s.ApplyAsync(DistribuidoraId, "token-1"))
            .Should().ThrowExactlyAsync<InvalidOperationException>().WithMessage("something else");
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public Task ApplyAsync_ConflictOrUnprocessableWithoutAJsonBody_ThrowsHttpRequestException(HttpStatusCode status)
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(status) { Content = new StringContent("<html>proxy</html>") });

        return Sut(handler).Invoking(s => s.ApplyAsync(DistribuidoraId, "token-1")).Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public Task ApplyAsync_BadRequestWithAMessage_ThrowsWithTheServersMessage()
    {
        var handler = new FakeHttpMessageHandler(_ => Json(new { message = "'token' is required." }, HttpStatusCode.BadRequest));

        return Sut(handler).Invoking(s => s.ApplyAsync(DistribuidoraId, "token-1"))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("'token' is required.");
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public Task ApplyAsync_OtherErrors_ThrowHttpRequestException(HttpStatusCode status)
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(status));

        return Sut(handler).Invoking(s => s.ApplyAsync(DistribuidoraId, "token-1")).Should().ThrowAsync<HttpRequestException>();
    }

    // ── Corrections ───────────────────────────────────────────────────────────

    [Fact]
    public async Task GetCorrectionsPageAsync_SendsPageAndPageSize_AndUnwrapsTheEnvelope()
    {
        var correction = new FaturamentoPostingCorrection
        {
            RunId = Guid.NewGuid(),
            DistribuidoraId = DistribuidoraId,
            PostingId = Guid.NewGuid(),
            ServiceOrderId = "fis-1",
            MunicipioId = Guid.NewGuid(),
            Competencia = "2026-03",
            Outcome = InspectionRecalculationOutcome.Unchanged,
            OldKwh = 10m,
            NewKwh = 10m,
            RequestedBy = "ana",
            AppliedAt = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero),
        };
        var handler = new FakeHttpMessageHandler(_ => Json(new { items = new[] { correction }, totalCount = 26, page = 2, pageSize = 25 }));

        var page = await Sut(handler).GetCorrectionsPageAsync(DistribuidoraId, 2, 25);

        var request = handler.Requests.Single();
        request.Method.Should().Be(HttpMethod.Get);
        request.RequestUri!.PathAndQuery.Should().Be(
            $"/api/ip-billing/distribuidoras/{DistribuidoraId}/inspection-recalculation/corrections?page=2&pageSize=25");
        page.TotalCount.Should().Be(26);
        page.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(correction);
    }

    [Theory]
    [InlineData(0, 25)]
    [InlineData(1, 0)]
    public async Task GetCorrectionsPageAsync_PageOrPageSizeBelowOne_Throws_WithoutCallingTheServer(int page, int pageSize)
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));

        await Sut(handler).Invoking(s => s.GetCorrectionsPageAsync(DistribuidoraId, page, pageSize))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
        handler.Requests.Should().BeEmpty();
    }

    [Fact]
    public Task GetCorrectionsPageAsync_ServerError_Throws()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        return Sut(handler).Invoking(s => s.GetCorrectionsPageAsync(DistribuidoraId, 1, 25)).Should().ThrowAsync<HttpRequestException>();
    }

    // ── Lamp detail required from ─────────────────────────────────────────────

    [Fact]
    public async Task SetLampDetailRequiredFromAsync_PutsTheCompetencia()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        await Sut(handler).SetLampDetailRequiredFromAsync(DistribuidoraId, "2026-01");

        var request = handler.Requests.Single();
        request.Method.Should().Be(HttpMethod.Put);
        request.RequestUri!.AbsolutePath.Should().Be($"/api/ip-billing/distribuidoras/{DistribuidoraId}/lamp-detail-required-from");
        (await request.Content!.ReadAsStringAsync()).Should().Be("{\"competencia\":\"2026-01\"}");
    }

    [Fact]
    public async Task SetLampDetailRequiredFromAsync_Null_SendsANullCompetencia()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        await Sut(handler).SetLampDetailRequiredFromAsync(DistribuidoraId, null);

        (await handler.Requests.Single().Content!.ReadAsStringAsync()).Should().Be("{\"competencia\":null}");
    }

    [Fact]
    public Task SetLampDetailRequiredFromAsync_BadRequest_ThrowsWithTheServersMessage()
    {
        var handler = new FakeHttpMessageHandler(_ =>
            Json(new { message = "'2026-13' is not a valid 'yyyy-MM' competência." }, HttpStatusCode.BadRequest));

        return Sut(handler).Invoking(s => s.SetLampDetailRequiredFromAsync(DistribuidoraId, "2026-13"))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("'2026-13' is not a valid 'yyyy-MM' competência.");
    }

    [Fact]
    public Task SetLampDetailRequiredFromAsync_NotFound_Throws()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        return Sut(handler).Invoking(s => s.SetLampDetailRequiredFromAsync(DistribuidoraId, "2026-01"))
            .Should().ThrowAsync<HttpRequestException>();
    }
}
