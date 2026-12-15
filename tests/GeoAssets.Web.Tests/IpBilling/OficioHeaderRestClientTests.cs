using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.IpBilling.Oficio;
using GeoAssets.Web.Services.IpBilling.Rest;
using GeoAssets.Web.Tests.Identity;
using Xunit;

namespace GeoAssets.Web.Tests.IpBilling;

/// <summary>
/// XD01-689: <see cref="OficioRestClient.GetHeaderAsync"/> reads <c>GET oficio/{orderId}/header</c> — the view on a 200,
/// null on the server's 404 (no header, or an order the caller can't see), an <see cref="HttpRequestException"/> otherwise.
/// </summary>
public sealed class OficioHeaderRestClientTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly Guid MunicipioId = new("2b3c4d5e-6f7a-4b8c-9d0e-1f2a3b4c5d6e");

    private static HttpClient Client(FakeHttpMessageHandler handler) =>
        new(handler) { BaseAddress = new Uri("http://test/api/ip-billing/") };

    private static HttpResponseMessage Json<T>(T body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(body, options: Web) };

    [Fact]
    public async Task GetHeaderAsync_GetsTheOrdersHeaderRoute_AndDeserializesTheView()
    {
        var handler = new FakeHttpMessageHandler(_ => Json(new
        {
            serviceOrderId = "order-1",
            municipioId = MunicipioId,
            competencia = "2026-03",
            numeroPrefeitura = "OF-2026-689",
            isValidated = true,
        }));
        using var http = Client(handler);

        var header = await new OficioRestClient(http).GetHeaderAsync("order-1");

        var request = handler.Requests.Single();
        request.Method.Should().Be(HttpMethod.Get);
        request.RequestUri!.AbsoluteUri.Should().Be("http://test/api/ip-billing/oficio/order-1/header");
        header.Should().Be(new OficioHeaderView("order-1", MunicipioId, "2026-03", "OF-2026-689", IsValidated: true));
    }

    [Fact]
    public async Task GetHeaderAsync_EscapesTheOrderId()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var http = Client(handler);

        await new OficioRestClient(http).GetHeaderAsync("order 1/../x?y");

        handler.Requests.Single().RequestUri!.AbsoluteUri
            .Should().Be("http://test/api/ip-billing/oficio/order%201%2F..%2Fx%3Fy/header");
    }

    [Fact]
    public async Task GetHeaderAsync_AHeaderWithoutANumero_DeserializesItAsNull()
    {
        var handler = new FakeHttpMessageHandler(_ => Json(new
        {
            serviceOrderId = "order-1",
            municipioId = MunicipioId,
            competencia = "2026-03",
            numeroPrefeitura = (string?)null,
            isValidated = false,
        }));
        using var http = Client(handler);

        var header = await new OficioRestClient(http).GetHeaderAsync("order-1");

        header!.NumeroPrefeitura.Should().BeNull();
    }

    [Fact]
    public async Task GetHeaderAsync_404_IsNull()
    {
        var handler = new FakeHttpMessageHandler(_ => Json(new { message = "No Ofício header for order 'order-1'." }, HttpStatusCode.NotFound));
        using var http = Client(handler);

        var header = await new OficioRestClient(http).GetHeaderAsync("order-1");

        header.Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task GetHeaderAsync_AnyOtherFailure_ThrowsHttpRequestException(HttpStatusCode status)
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(status));
        using var http = Client(handler);

        var act = () => new OficioRestClient(http).GetHeaderAsync("order-1");

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(status);
    }
}
