using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using WireMock.Server;
using Xunit;
using Xunit.Abstractions;

namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>
/// XD01-529 — the WMS provider (<c>wms</c> plugin). It only describes a remote endpoint: connecting sends nothing, whatever
/// the server would answer, and the map fetches the GetMap tiles in <c>geoassets.js</c> — driven over the wire, with the
/// faults, by <c>tests/js/geoassets.wms-tiles.test.mjs</c>, which <see cref="TheMapsGetMapTileFetch_PassesItsWireTests"/> runs.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Providers")]
public sealed class WmsProviderWireTests(ITestOutputHelper output) : IDisposable
{
    private static readonly TimeSpan NodeTimeout = TimeSpan.FromMinutes(2);

    private readonly WireMockServer _server = WireMockServer.Start();
    private readonly ProviderHost _host = new();

    public void Dispose()
    {
        _host.Dispose();
        _server.Stop();
        _server.Dispose();
    }

    [Theory]
    [InlineData(nameof(WireFault.BadGateway))]
    [InlineData(nameof(WireFault.WrongContentType))]
    public async Task Connect_DescribesTheGetMapEndpoint_AndSendsNothing(string faultName)
    {
        var fault = Enum.Parse<WireFault>(faultName);
        _server.Given(WireMock.RequestBuilders.Request.Create().UsingAnyMethod()).RespondWith(WireStubs.Fault(fault));

        var provider = await _host.ConnectAsync("wms", ("url", _server.Url + "/api/geoassets/"), ("layerName", "coelba:poste"), ("tenantDomain", "coelba.local"));

        var wms = provider.Should().BeAssignableTo<IWmsProvider>().Subject;
        wms.WmsBaseUrl.Should().Be(_server.Url + "/api/geoassets/wms");
        wms.WmsLayerName.Should().Be("coelba:poste");
        wms.WmsFormat.Should().Be("image/png");
        wms.WmsTenantDomain.Should().Be("coelba.local");
        ((IProviderCapabilities)provider).RenderCapabilities.Should().Be(ProviderRenderCapabilities.RasterTiles);
        provider.GetAll().Should().BeEmpty();
        _server.LogEntries.Should().BeEmpty("the tiles are the map's requests, not the provider's");
    }

    [Fact]
    public Task ATenantDomainThatIsNotAHostName_IsRefusedAsTheContractAsks()
    {
        var connect = () => _host.ConnectAsync("wms", ("url", _server.Url!), ("tenantDomain", "not a host"));

        return connect.Should().ThrowAsync<InvalidOperationException>().WithMessage("Tenant domain 'not a host' is not a host name*");
    }

    [Fact]
    public async Task TheMapsGetMapTileFetch_PassesItsWireTests()
    {
        var (exitCode, transcript) = await ProcessRunner.RunAsync(
            "node", ["--test", "tests/js/geoassets.wms-tiles.test.mjs"], RepositoryRoot.Path, NodeTimeout);

        output.WriteLine(transcript);
        exitCode.Should().Be(0, "every case of tests/js/geoassets.wms-tiles.test.mjs passes:{0}{1}", Environment.NewLine, transcript);
    }
}
