using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Services;
using GeoAssets.Workflow.Orders;
using Xunit;

namespace GeoAssets.Workflow.Rest.Tests;

/// <summary>
/// XD01-522 — the REST-backed repository sends an order's source and turns the server's refusals of it (XD01-519's 400
/// <c>orders.source-invalid</c>, 422 <c>orders.source-unsupported</c>, 403 <c>orders.source-not-owned</c>) into the
/// <see cref="ServiceOrderSourceException"/> the store throws; other answers with those statuses are unchanged.
/// </summary>
public class RestServiceOrderRepositorySourceTests
{
    private static RestServiceOrderRepository Sut(FakeHttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://test/") });

    private static HttpResponseMessage Problem(HttpStatusCode status, string code) =>
        new(status)
        {
            Content = JsonContent.Create(
                new { type = "about:blank", title = "Refused", status = (int)status, detail = "The order's source is refused.", code, sourceTenantDomain = "coelba.local" },
                options: GeoJsonSerializer.Options),
        };

    private static ServiceOrder Order() => new()
    {
        Id = "ord-1", OrderTypeId = "pole-work", Status = ServiceOrderStatus.Draft, SourceTenantDomain = "coelba.local",
    };

    [Fact]
    public async Task AddAsync_SendsTheOrdersSource()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Created));

        await Sut(handler).AddAsync(Order());

        using var json = JsonDocument.Parse(await handler.Requests.Single().Content!.ReadAsStringAsync());
        json.RootElement.GetProperty("sourceTenantDomain").GetString().Should().Be("coelba.local");
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, ServiceOrderSource.InvalidCode)]
    [InlineData(HttpStatusCode.UnprocessableEntity, ServiceOrderSource.UnsupportedCode)]
    [InlineData(HttpStatusCode.Forbidden, ServiceOrderSource.NotOwnedCode)]
    public async Task AddAsync_ARefusedSource_ThrowsServiceOrderSourceException_NamingTheCodeAndTheSource(HttpStatusCode status, string code)
    {
        var handler = new FakeHttpMessageHandler(_ => Problem(status, code));

        var act = () => Sut(handler).AddAsync(Order());

        var thrown = (await act.Should().ThrowAsync<ServiceOrderSourceException>()).Which;
        thrown.Code.Should().Be(code);
        thrown.SourceTenantDomain.Should().Be("coelba.local");
        thrown.OrderId.Should().Be("ord-1");
        thrown.Message.Should().Be("The order's source is refused.");
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public async Task AddAsync_AnotherProblemWithTheSameStatus_IsStillAnHttpFailure(HttpStatusCode status)
    {
        var handler = new FakeHttpMessageHandler(_ => Problem(status, "orders.something-else"));

        var act = () => Sut(handler).AddAsync(Order());

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(status);
    }

    [Fact]
    public async Task AddAsync_AForbiddenWithNoProblemBody_IsStillAnHttpFailure()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));

        var act = () => Sut(handler).AddAsync(Order());

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AddAsync_ABadRequestThatIsNotASourceRefusal_KeepsItsOwnTranslation()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = JsonContent.Create(new { orderTypeId = "pole-work", errors = new[] { "ticketNumber is required" } }, options: GeoJsonSerializer.Options),
        });

        var act = () => Sut(handler).AddAsync(Order());

        (await act.Should().ThrowAsync<ServiceOrderAttributeValidationException>()).Which.Errors.Should().Equal("ticketNumber is required");
    }
}
