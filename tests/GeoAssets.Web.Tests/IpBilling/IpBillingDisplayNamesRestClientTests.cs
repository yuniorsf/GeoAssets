using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.IpBilling.FaturamentoLedger;
using GeoAssets.IpBilling.Oficio;
using GeoAssets.Web.Services.IpBilling.Rest;
using GeoAssets.Web.Tests.Identity;
using Xunit;

namespace GeoAssets.Web.Tests.IpBilling;

/// <summary>
/// XD01-683 through the Web's IP-billing REST clients: the human-readable fields the server adds — the duplicate-número
/// 409's <c>municipioName</c>/<c>existingOrderTitle</c>, and a faturamento's or a batch skip's
/// <c>municipioName</c>/<c>municipioUf</c> — reach the caller, and a body without them (an older server) leaves them null.
/// </summary>
public sealed class IpBillingDisplayNamesRestClientTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly Guid MunicipioId = new("11111111-1111-1111-1111-111111111111");

    private static HttpClient Client(FakeHttpMessageHandler handler) =>
        new(handler) { BaseAddress = new Uri("http://test/api/ip-billing/") };

    private static HttpResponseMessage Json<T>(T body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(body, options: Web) };

    private static async Task<int> UploadAsync(OficioRestClient client)
    {
        using var file = new MemoryStream([0x01]);
        return await client.UploadAsync("order-2", "OF-2026-002", file, "oficio.xlsx");
    }

    [Fact]
    public async Task Oficio_UploadAsync_DuplicateNumero_CarriesTheMunicipiosNameAndTheExistingOrdersTitle()
    {
        var handler = new FakeHttpMessageHandler(_ => Json(
            new
            {
                message = "São Paulo already has an active Ofício número 'OF-2026-002' on order 'Ofício 2026-03'.",
                municipioId = MunicipioId,
                numeroPrefeitura = "OF-2026-002",
                existingServiceOrderId = "order-1",
                municipioName = "São Paulo",
                existingOrderTitle = "Ofício 2026-03",
            },
            HttpStatusCode.Conflict));

        var act = () => UploadAsync(new OficioRestClient(Client(handler)));

        var rejected = (await act.Should().ThrowAsync<OficioDuplicateNumeroRejectedException>()).Which;
        rejected.MunicipioName.Should().Be("São Paulo");
        rejected.ExistingOrderTitle.Should().Be("Ofício 2026-03");
        rejected.MunicipioId.Should().Be(MunicipioId);
        rejected.NumeroPrefeitura.Should().Be("OF-2026-002");
        rejected.ExistingServiceOrderId.Should().Be("order-1");
        rejected.Message.Should().Contain("São Paulo");
    }

    [Fact]
    public async Task Oficio_UploadAsync_DuplicateNumero_FromAnOlderServer_LeavesTheNamesNull()
    {
        var handler = new FakeHttpMessageHandler(_ => Json(
            new
            {
                message = "Município already has an active Ofício número.",
                municipioId = MunicipioId,
                numeroPrefeitura = "OF-2026-002",
                existingServiceOrderId = "order-1",
            },
            HttpStatusCode.Conflict));

        var act = () => UploadAsync(new OficioRestClient(Client(handler)));

        var rejected = (await act.Should().ThrowAsync<OficioDuplicateNumeroRejectedException>()).Which;
        rejected.MunicipioName.Should().BeNull();
        rejected.ExistingOrderTitle.Should().BeNull();
        rejected.ExistingServiceOrderId.Should().Be("order-1");
    }

    [Fact]
    public async Task Faturamento_ConsultaAsync_DeserializesTheMunicipiosNameAndUf()
    {
        var handler = new FakeHttpMessageHandler(_ => Json(new[]
        {
            new
            {
                id = Guid.NewGuid(),
                municipioId = MunicipioId,
                competencia = "2026-03",
                kwhFaturado = 777m,
                createdAt = DateTimeOffset.UnixEpoch,
                municipioName = "São Paulo",
                municipioUf = "SP",
            },
        }));

        var result = await new FaturamentoRestClient(Client(handler)).ConsultaAsync(MunicipioId, "2026-03");

        result.Should().ContainSingle();
        result[0].MunicipioName.Should().Be("São Paulo");
        result[0].MunicipioUf.Should().Be("SP");
        result[0].KwhFaturado.Should().Be(777m);
    }

    [Fact]
    public async Task Faturamento_ConsultaAsync_FromAnOlderServer_LeavesTheNameAndUfNull()
    {
        var handler = new FakeHttpMessageHandler(_ => Json(new[]
        {
            new { id = Guid.NewGuid(), municipioId = MunicipioId, competencia = "2026-03", kwhFaturado = 1m, createdAt = DateTimeOffset.UnixEpoch },
        }));

        var result = await new FaturamentoRestClient(Client(handler)).ConsultaAsync(MunicipioId, null);

        result.Should().ContainSingle();
        result[0].MunicipioName.Should().BeNull();
        result[0].MunicipioUf.Should().BeNull();
    }

    [Fact]
    public async Task Faturamento_BatchLoadAsync_DeserializesTheNamesOnAppliedRowsAndSkips()
    {
        var skippedMunicipio = Guid.NewGuid();
        var handler = new FakeHttpMessageHandler(_ => Json(new
        {
            applied = new[]
            {
                new
                {
                    id = Guid.NewGuid(), municipioId = MunicipioId, competencia = "2026-03", kwhFaturado = 200m,
                    createdAt = DateTimeOffset.UnixEpoch, municipioName = "São Paulo", municipioUf = "SP",
                },
            },
            skipped = new[]
            {
                new
                {
                    municipioId = skippedMunicipio, competencia = "2026-03", reason = "Faturamento já cadastrado",
                    municipioName = "Campinas", municipioUf = "SP",
                },
            },
        }));

        var result = await new FaturamentoRestClient(Client(handler)).BatchLoadAsync(
            [new FaturamentoBatchItem(MunicipioId, "2026-03", 200m), new FaturamentoBatchItem(skippedMunicipio, "2026-03", 1m)], "operator");

        result.Applied.Should().ContainSingle().Which.MunicipioName.Should().Be("São Paulo");
        var skip = result.Skipped.Should().ContainSingle().Which;
        skip.MunicipioId.Should().Be(skippedMunicipio);
        skip.Reason.Should().Be("Faturamento já cadastrado");
        skip.MunicipioName.Should().Be("Campinas");
        skip.MunicipioUf.Should().Be("SP");
    }

    [Fact]
    public async Task Faturamento_RecargaAsync_ASkipFromAnOlderServer_LeavesTheNameAndUfNull()
    {
        var handler = new FakeHttpMessageHandler(_ => Json(new
        {
            applied = Array.Empty<object>(),
            skipped = new[] { new { municipioId = MunicipioId, competencia = "2026-03", reason = "Faturamento inexistente" } },
        }));

        var result = await new FaturamentoRestClient(Client(handler)).RecargaAsync(MunicipioId, "2026-03", 5m, "operator");

        var skip = result.Skipped.Should().ContainSingle().Which;
        skip.MunicipioName.Should().BeNull();
        skip.MunicipioUf.Should().BeNull();
    }
}
