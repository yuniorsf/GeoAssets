using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.FieldService.Contractors;
using GeoAssets.Shared.Services.FieldWork;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.FieldWork;

/// <summary>XD01-645: the inspection and US catalog routes over HTTP — requests, and each refusal.</summary>
public sealed class RestFieldWorkInspectionClientTests
{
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

    private static HttpClient Http(Handler handler) => new(handler) { BaseAddress = new Uri("http://gw.test/api/field-service/") };

    private static HttpResponseMessage Json(HttpStatusCode status, string json, string mediaType = "application/json") =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, mediaType) };

    [Fact]
    public async Task Inspect_PostsTheVersionAndCatalog_AndReadsWhatWasPosted()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.OK,
            """{"serviceOrderId":"fw 1","totalUs":12.5,"totalBrl":125.00,"postingCount":2,"outboxMessageId":"6d1f8c2e-6b7e-4a1f-9a55-6f2b3c4d5e6f"}"""));

        var outcome = await new RestFieldWorkInspectionClient(Http(handler)).InspectAsync("fw 1", [1, 2]);

        handler.Last!.RequestUri!.AbsoluteUri.Should().Be("http://gw.test/api/field-service/orders/fw%201/inspect");
        using var body = JsonDocument.Parse(handler.Body!);
        body.RootElement.GetProperty("rowVersion").GetString().Should().Be("AQI=");
        body.RootElement.GetProperty("catalogInstanceId").GetString().Should().Be(RestFieldWorkInspectionClient.CatalogInstanceId);
        outcome.Should().Be(new FieldWorkInspectionOutcome(FieldWorkInspectionResult.Inspected, 12.5m, 125.00m, 2));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, FieldWorkInspectionResult.Stale)]
    [InlineData(HttpStatusCode.BadRequest, FieldWorkInspectionResult.Refused)]
    [InlineData(HttpStatusCode.NotFound, FieldWorkInspectionResult.NotFound)]
    public async Task Inspect_ARefusal_IsTold(HttpStatusCode status, FieldWorkInspectionResult expected)
    {
        var handler = new Handler(_ => Json(status, "\"Transition from 'Inspected' to 'Inspected' is not valid.\""));

        var outcome = await new RestFieldWorkInspectionClient(Http(handler)).InspectAsync("fw-1", [1]);

        outcome.Result.Should().Be(expected);
        if (expected == FieldWorkInspectionResult.Refused)
            outcome.Message.Should().StartWith("Transition from");
    }

    [Fact]
    public async Task Catalog_PageAndFilter_AreAskedFor()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.OK,
            """{"items":[{"id":"6d1f8c2e-6b7e-4a1f-9a55-6f2b3c4d5e6f","itemCode":"US-EL-014","description":"d","unit":"un","baseUsFactor":2,"regionalMultiplier":1,"monetaryConversionRate":10,"effectiveFrom":"2026-01-01T00:00:00Z","effectiveTo":null}],"totalCount":51}"""));

        var page = await new RestUsCatalogClient(Http(handler)).GetPageAsync(" US-EL ", 2, 50);

        handler.Last!.RequestUri!.PathAndQuery.Should().Be("/api/field-service/us-catalog?page=2&pageSize=50&itemCode=US-EL");
        page.TotalCount.Should().Be(51);
        page.Items.Should().ContainSingle().Which.ItemCode.Should().Be("US-EL-014");
    }

    [Fact]
    public async Task Catalog_AnOverlappingVersion_AndARefusal_AreTold()
    {
        var request = new UsCatalogEntryRequest("US-1", null, "un", 1m, 1m, 1m, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var overlap = await new RestUsCatalogClient(Http(new Handler(_ => Json(HttpStatusCode.Conflict,
            """{"type":"us-catalog.version-overlap","title":"A new version must take effect after every earlier version of the item.","status":409,"code":"us-catalog.version-overlap"}""",
            "application/problem+json")))).AddAsync(request);
        var refused = await new RestUsCatalogClient(Http(new Handler(_ => Json(HttpStatusCode.BadRequest, "\"A unit of 1 to 32 characters is required.\""))))
            .EditAsync(Guid.NewGuid(), new UsCatalogEntryEdit(null, "", 1m, 1m, 1m));

        overlap.Result.Should().Be(UsCatalogWriteResult.VersionOverlap);
        refused.Should().Be(new UsCatalogWriteOutcome(UsCatalogWriteResult.Refused, Message: "A unit of 1 to 32 characters is required."));
    }

    [Fact]
    public async Task Catalog_ASavedVersion_IsReadBack()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.Created,
            """{"id":"6d1f8c2e-6b7e-4a1f-9a55-6f2b3c4d5e6f","itemCode":"US-1","description":"","unit":"un","baseUsFactor":1,"regionalMultiplier":1,"monetaryConversionRate":1,"effectiveFrom":"2026-01-01T00:00:00Z","effectiveTo":null}"""));

        var outcome = await new RestUsCatalogClient(Http(handler))
            .AddAsync(new UsCatalogEntryRequest("US-1", null, "un", 1m, 1m, 1m, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

        handler.Last!.Method.Should().Be(HttpMethod.Post);
        handler.Last.RequestUri!.PathAndQuery.Should().Be("/api/field-service/us-catalog");
        outcome.Result.Should().Be(UsCatalogWriteResult.Saved);
        outcome.Entry!.ItemCode.Should().Be("US-1");
    }
}
