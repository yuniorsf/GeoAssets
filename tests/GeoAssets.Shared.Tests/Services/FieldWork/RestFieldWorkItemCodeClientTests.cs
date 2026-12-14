using System.Net;
using System.Text;
using FluentAssertions;
using GeoAssets.FieldService.Contractors;
using GeoAssets.Shared.Services.FieldWork;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.FieldWork;

/// <summary>XD01-674: the order's catalog item codes over HTTP — the request's shape, the answer read, and a refusal as none.</summary>
public sealed class RestFieldWorkItemCodeClientTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            return Task.FromResult(respond(request));
        }
    }

    private static RestFieldWorkItemCodeClient Client(Handler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://fs.test/api/field-service/orders/") });

    [Fact]
    public async Task GetPage_AsksTheOrdersCatalogItems_AndReadsTheServersAnswer()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"items":[{"itemCode":"E2E-US-CABLE-01","description":"Lançamento de cabo"},{"itemCode":"E2E-US-POLE-INSPECT","description":"Inspeção de poste"}],"totalCount":2}""",
                Encoding.UTF8, "application/json"),
        });

        var page = await Client(handler).GetPageAsync("fw 1", 2, 100);

        handler.Last!.RequestUri!.AbsoluteUri.Should().Be("http://fs.test/api/field-service/orders/fw%201/us-catalog-items?page=2&pageSize=100");
        page!.TotalCount.Should().Be(2);
        page.Items.Should().Equal(
            new UsCatalogItemCode("E2E-US-CABLE-01", "Lançamento de cabo"), new UsCatalogItemCode("E2E-US-POLE-INSPECT", "Inspeção de poste"));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task GetPage_Refused_IsNone(HttpStatusCode status)
    {
        var handler = new Handler(_ => new HttpResponseMessage(status));

        (await Client(handler).GetPageAsync("fw-1", 1, 100)).Should().BeNull();
    }
}
