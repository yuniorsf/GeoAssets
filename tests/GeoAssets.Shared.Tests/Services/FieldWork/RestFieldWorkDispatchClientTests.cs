using System.Net;
using System.Text;
using FluentAssertions;
using GeoAssets.Shared.Services.FieldWork;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.FieldWork;

/// <summary>XD01-650: the dispatcher's FieldService routes over HTTP — the list's paging and each dispatch refusal.</summary>
public sealed class RestFieldWorkDispatchClientTests
{
    private static readonly Guid Bimbo = new("b1b00000-0000-4000-8000-000000000650");

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return respond(request);
        }
    }

    private static RestFieldWorkDispatchClient Client(Handler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://gw.test/api/field-service/") });

    private static HttpResponseMessage Json(HttpStatusCode status, string json, string mediaType = "application/json") =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, mediaType) };

    [Fact]
    public async Task GetOrders_AsksForThePageAndState_AndReadsTheSummaries()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.OK, """
            {"items":[{"id":"fw-1","title":"Pole 7","orderTypeId":"field-work","status":"Scheduled","assignedTo":null,
              "contractorOrganizationId":null,"createdAt":"2026-12-01T00:00:00Z","updatedAt":null,"scheduledAt":null,"rowVersion":"AQI="}],
             "totalCount":26}
            """));

        var page = await Client(handler).GetOrdersAsync("Scheduled", 2, 25);

        handler.Last!.RequestUri!.PathAndQuery.Should().Be("/api/field-service/orders?page=2&pageSize=25&status=Scheduled");
        page.TotalCount.Should().Be(26);
        page.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Id = "fw-1", Status = "Scheduled", RowVersion = new byte[] { 1, 2 } });
    }

    [Fact]
    public async Task Dispatch_PostsTheContractorTechnicianAndVersion_AndReadsTheNewState()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.OK, """{"serviceOrderId":"fw 1","status":"Dispatched","rowVersion":"AwQ="}"""));

        var outcome = await Client(handler).DispatchAsync("fw 1", Bimbo, "oid-tiago", [1, 2]);

        handler.Last!.Method.Should().Be(HttpMethod.Post);
        handler.Last.RequestUri!.AbsoluteUri.Should().Be("http://gw.test/api/field-service/orders/fw%201/contractor-dispatch");
        using var body = System.Text.Json.JsonDocument.Parse(handler.Body!);
        body.RootElement.GetProperty("contractorOrganizationId").GetGuid().Should().Be(Bimbo);
        body.RootElement.GetProperty("technicianUserId").GetString().Should().Be("oid-tiago");
        body.RootElement.GetProperty("rowVersion").GetString().Should().Be("AQI=");
        outcome.Should().BeEquivalentTo(new { Result = FieldWorkDispatchResult.Dispatched, Status = "Dispatched", RowVersion = new byte[] { 3, 4 } });
    }

    [Theory]
    [InlineData("field-work.contractor-not-granted", FieldWorkDispatchResult.ContractorNotGranted)]
    [InlineData("field-work.contractor-grant-ambiguous", FieldWorkDispatchResult.ContractorGrantAmbiguous)]
    public async Task Dispatch_TheGrantRefusals_AreTold(string code, FieldWorkDispatchResult expected)
    {
        var handler = new Handler(_ => Json(HttpStatusCode.Conflict,
            $$"""{"type":"{{code}}","title":"t","status":409,"code":"{{code}}"}""", "application/problem+json"));

        (await Client(handler).DispatchAsync("fw-1", Bimbo, "oid-tiago", [1])).Result.Should().Be(expected);
    }

    [Fact]
    public async Task Dispatch_AnotherConflict_IsAStaleOrder()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.Conflict, "\"This order was modified by another writer since it was last read. Reload and retry.\""));

        var outcome = await Client(handler).DispatchAsync("fw-1", Bimbo, "oid-tiago", [1]);

        outcome.Result.Should().Be(FieldWorkDispatchResult.Stale);
        outcome.Message.Should().StartWith("This order was modified");
    }

    [Fact]
    public async Task Dispatch_ABadRequest_IsRefusedWithItsMessage_AndA404_IsNotFound()
    {
        var refused = await Client(new Handler(_ => Json(HttpStatusCode.BadRequest, "\"An order in 'Draft' can't be dispatched.\"")))
            .DispatchAsync("fw-1", Bimbo, "oid-tiago", [1]);
        var missing = await Client(new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)))
            .DispatchAsync("fw-1", Bimbo, "oid-tiago", [1]);

        refused.Should().BeEquivalentTo(new { Result = FieldWorkDispatchResult.Refused, Message = "An order in 'Draft' can't be dispatched." });
        missing.Result.Should().Be(FieldWorkDispatchResult.NotFound);
    }
}
