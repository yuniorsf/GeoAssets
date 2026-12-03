using System.Globalization;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Rendering;
using GeoAssets.Provider.Rest;
using Xunit;

namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>
/// XD01-529 — the REST provider (<c>rest</c> plugin) over the wire, against a WireMock GeoAssets server: what it requests
/// (the kernel's catalog and styling, a silo's styling and <c>write-access</c> under <c>X-Tenant-Domain</c>, the viewport's
/// <c>features/bounds</c> pages, a feature by id) and how each injected fault surfaces at its boundary. Characterisation:
/// the assertions pin the behavior as implemented — see the report of XD01-529 for the faults the plugin contract says
/// should be translated (<see cref="Core.Interfaces.IProviderPlugin.CreateAsync"/>: "throw InvalidOperationException with a
/// user-friendly message") but surface raw.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Providers")]
public sealed class RestProviderWireTests : IAsyncDisposable
{
    private const string Silo = "coelba.local";

    private readonly RestWireServer _wire = new();
    private readonly ProviderHost _host = new();

    public ValueTask DisposeAsync()
    {
        _host.Dispose();
        return _wire.DisposeAsync();
    }

    // ── Healthy wire ──────────────────────────────────────────────────────────

    [Fact]
    public async Task TheKernelsEntry_LoadsItsCatalogAndStyling_WithoutATenantHeader()
    {
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        provider.GetAll().Select(f => f.Id).Should().Equal("p1", "p2");
        provider.TenantDomain.Should().BeNull();
        provider.RenderCapabilities.Should().Be(RestAssetProvider.Capabilities);
        _wire.Server.LogEntries.Select(e => e.Path()).Should().BeEquivalentTo(
            [$"{RestWireServer.ApiPath}/features", $"{RestWireServer.ApiPath}/asset-types", $"{RestWireServer.ApiPath}/layers", $"{RestWireServer.ApiPath}/layer-rules"],
            "the kernel's entry never asks for write-access");
        _wire.Server.LogEntries.Should().OnlyContain(e => e.Header("X-Tenant-Domain") == null);
    }

    [Fact]
    public async Task ASilosEntry_SendsItsTenantDomainOnEveryRequest_ReadsItsWriteAccess_AndNeverListsTheFeatures()
    {
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase, Silo);
        await provider.GetByIdAsync("p1");
        await provider.GetInBoundsJsonAsync(new ViewportQuery(new BoundingBox(-39, -13, -38, -12), 15));

        provider.GetAll().Should().BeEmpty("a silo's features come one viewport page at a time");
        provider.WriteAccess.Should().Be(RestWireServer.FullAccess);
        provider.RenderCapabilities.Should().Be(RestAssetProvider.SiloCapabilities | ProviderRenderCapabilities.InteractiveEditing);
        _wire.Server.LogEntries.Select(e => e.Path()).Should().NotContain($"{RestWireServer.ApiPath}/features");
        _wire.Server.LogEntries.Select(e => e.Path()).Should().Contain(
            [$"{RestWireServer.ApiPath}/features/write-access", $"{RestWireServer.ApiPath}/features/p1", $"{RestWireServer.ApiPath}/features/bounds"]);
        _wire.Server.LogEntries.Should().HaveCount(6).And.OnlyContain(e => string.Equals(e.Header("X-Tenant-Domain"), Silo, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AWideViewport_IsFetchedAsFourBoundsPages_WithInvariantCoordinatesAndTheZoom()
    {
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
        List<string> chunks = [];
        try
        {
            await foreach (var chunk in provider.GetInBoundsRawJsonChunksAsync(new ViewportQuery(new BoundingBox(-50, -20, -30, -5.5), 6)))
                chunks.Add(chunk);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        chunks.Should().HaveCount(4).And.OnlyContain(c => c.Contains("\"p1\"", StringComparison.Ordinal));
        _wire.Received("GET", "/features/bounds").Select(e => e.RawQuery()).Should().BeEquivalentTo(
        [
            "?minLon=-50&minLat=-20&maxLon=-40&maxLat=-12.75&zoom=6",
            "?minLon=-40&minLat=-20&maxLon=-30&maxLat=-12.75&zoom=6",
            "?minLon=-50&minLat=-12.75&maxLon=-40&maxLat=-5.5&zoom=6",
            "?minLon=-40&minLat=-12.75&maxLon=-30&maxLat=-5.5&zoom=6",
        ]);
    }

    [Fact]
    public async Task ASmallViewport_IsOneBoundsPage_ParsedAsJsonElements()
    {
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        var features = await provider.GetInBoundsJsonAsync(new ViewportQuery(new BoundingBox(-38.6, -13.0, -38.4, -12.9), 17));

        features.Should().ContainSingle().Which.GetProperty("id").GetString().Should().Be("p1");
        _wire.Received("GET", "/features/bounds").Should().ContainSingle()
            .Which.RawQuery().Should().Be("?minLon=-38.6&minLat=-13&maxLon=-38.4&maxLat=-12.9&zoom=17");
    }

    [Fact]
    public async Task GetByIdAsync_ReadsTheFeatureWhole_AndANotFoundIsNull()
    {
        _wire.On(RestWireServer.Get("/features/p9"), WireStubs.Json(RestWireServer.Pole("p9", "Pole 9")));
        _wire.On(RestWireServer.Get("/features/gone"), WireStubs.Status(404));
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase, Silo);

        (await provider.GetByIdAsync("p9"))!.Properties.Name.Should().Be("Pole 9");
        provider.AsSync().GetById("p9")!.Properties.Name.Should().Be("Pole 9", "a feature read by id is held apart from the catalog");
        (await provider.GetByIdAsync("gone")).Should().BeNull();
    }

    // ── Faults ────────────────────────────────────────────────────────────────

    public static TheoryData<string, Type, HttpStatusCode?> ConnectFaults => new()
    {
        { nameof(WireFault.TooManyRequests), typeof(HttpRequestException), HttpStatusCode.TooManyRequests },
        { nameof(WireFault.BadGateway), typeof(HttpRequestException), HttpStatusCode.BadGateway },
        { nameof(WireFault.GatewayTimeout), typeof(HttpRequestException), HttpStatusCode.GatewayTimeout },
        { nameof(WireFault.SlowPastTimeout), typeof(TaskCanceledException), null },
        { nameof(WireFault.ConnectionReset), typeof(HttpRequestException), null },
        { nameof(WireFault.TruncatedResponse), typeof(JsonException), null },
        { nameof(WireFault.MalformedBody), typeof(JsonException), null },
        { nameof(WireFault.WrongContentType), typeof(JsonException), null },
    };

    /// <summary>
    /// The connect (<c>rest</c> plugin's <c>CreateAsync</c>): any fault on the catalog read fails it with the raw transport
    /// or parser exception — not the <see cref="InvalidOperationException"/> the plugin contract asks for — once, with no
    /// retry (a 429's <c>Retry-After</c> is not honoured). XD01-529 defect report: untranslated plugin failures.
    /// </summary>
    [Theory]
    [MemberData(nameof(ConnectFaults))]
    public async Task AFaultOnTheCatalogRead_FailsTheConnect_WithTheRawException_AndNoRetry(string faultName, Type expected, HttpStatusCode? status)
    {
        var fault = Enum.Parse<WireFault>(faultName);
        _host.UseClientTimeoutFor(fault);
        _wire.Inject(fault, RestWireServer.Get("/features"), $"GET {RestWireServer.ApiPath}/features ",
            JsonSerializer.Serialize(new[] { RestWireServer.Pole("p1", "Pole 1") }, Core.Services.GeoJsonSerializer.Options));

        var connect = () => _host.ConnectRestAsync(_wire.ApiBase);

        var thrown = (await connect.Should().ThrowAsync<Exception>()).Which;
        thrown.Should().BeAssignableTo(expected);
        (thrown as HttpRequestException)?.StatusCode.Should().Be(status);
        if (fault == WireFault.SlowPastTimeout)
            thrown.InnerException.Should().BeOfType<TimeoutException>("the client's own timeout, not a caller's cancellation");
        (await WireStubs.CountSentAsync(() => _wire.Sent("GET", "/features"))).Should().Be(1, "the provider never retries");
    }

    public static TheoryData<string> AllFaults => new(Enum.GetNames<WireFault>());

    /// <summary>A silo's <c>write-access</c> read: any fault is no access — the entry still connects, read-only.</summary>
    [Theory]
    [MemberData(nameof(AllFaults))]
    public async Task AFaultOnTheSilosWriteAccess_ConnectsTheEntryReadOnly(string faultName)
    {
        var fault = Enum.Parse<WireFault>(faultName);
        _host.UseClientTimeoutFor(fault);
        _wire.Inject(fault, RestWireServer.Get("/features/write-access"), $"GET {RestWireServer.ApiPath}/features/write-access ",
            JsonSerializer.Serialize(RestWireServer.FullAccess, Core.Services.GeoJsonSerializer.Options));

        using var provider = await _host.ConnectRestAsync(_wire.ApiBase, Silo);

        provider.WriteAccess.Should().Be(SiloFeatureWriteAccess.None);
        provider.RenderCapabilities.Should().Be(RestAssetProvider.SiloCapabilities);
        (await WireStubs.CountSentAsync(() => _wire.Sent("GET", "/features/write-access"))).Should().Be(1);
    }

    /// <summary>A read by id: any fault answers the copy held here (p1, from the catalog) — none for a feature never read (p9).</summary>
    [Theory]
    [MemberData(nameof(AllFaults))]
    public async Task AFaultOnAReadById_AnswersTheHeldCopy_OrNull(string faultName)
    {
        var fault = Enum.Parse<WireFault>(faultName);
        _host.UseClientTimeoutFor(fault);
        _wire.Inject(fault, RestWireServer.Get("/features/p?"), $"GET {RestWireServer.ApiPath}/features/p",
            JsonSerializer.Serialize(RestWireServer.Pole("p9", "Pole 9"), Core.Services.GeoJsonSerializer.Options));
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        (await provider.GetByIdAsync("p9")).Should().BeNull("p9 was never read");
        (await provider.GetByIdAsync("p1"))!.Properties.Name.Should().Be("Pole 1", "p1 is held from the catalog");
        (await WireStubs.CountSentAsync(() => _wire.Sent("GET", "/features/p9"))).Should().Be(1);
        (await WireStubs.CountSentAsync(() => _wire.Sent("GET", "/features/p1"))).Should().Be(1);
    }

    public static TheoryData<string, Type> ViewportFaults => new()
    {
        { nameof(WireFault.TooManyRequests), typeof(HttpRequestException) },
        { nameof(WireFault.BadGateway), typeof(HttpRequestException) },
        { nameof(WireFault.GatewayTimeout), typeof(HttpRequestException) },
        { nameof(WireFault.SlowPastTimeout), typeof(TaskCanceledException) },
        { nameof(WireFault.ConnectionReset), typeof(HttpRequestException) },
        { nameof(WireFault.TruncatedResponse), typeof(JsonException) },
        { nameof(WireFault.MalformedBody), typeof(JsonException) },
        { nameof(WireFault.WrongContentType), typeof(JsonException) },
    };

    /// <summary>A viewport page (<c>GetInBoundsJsonAsync</c>): any fault throws the raw exception to the map's viewport pass.</summary>
    [Theory]
    [MemberData(nameof(ViewportFaults))]
    public async Task AFaultOnAViewportPage_ThrowsTheRawException(string faultName, Type expected)
    {
        var fault = Enum.Parse<WireFault>(faultName);
        _host.UseClientTimeoutFor(fault);
        _wire.Inject(fault, RestWireServer.Get("/features/bounds"), $"GET {RestWireServer.ApiPath}/features/bounds",
            JsonSerializer.Serialize(new[] { RestWireServer.Pole("p1", "Pole 1") }, Core.Services.GeoJsonSerializer.Options));
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        var read = () => provider.GetInBoundsJsonAsync(new ViewportQuery(new BoundingBox(-39, -13, -38, -12), 14));

        (await read.Should().ThrowAsync<Exception>()).Which.Should().BeAssignableTo(expected);
        (await WireStubs.CountSentAsync(() => _wire.Sent("GET", "/features/bounds"))).Should().Be(1);
    }

    [Fact]
    public async Task AViewportPageThatIsNotAnArray_IsRefusedAsInvalidData()
    {
        _wire.On(RestWireServer.Get("/features/bounds"), WireStubs.RawJson("""{"type":"FeatureCollection","features":[]}"""));
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        var read = () => provider.GetInBoundsJsonAsync(new ViewportQuery(new BoundingBox(-39, -13, -38, -12)));

        await read.Should().ThrowAsync<InvalidDataException>();
    }

    /// <summary>The raw read the map prefers hands the body on unchecked: a 200 HTML page reaches the map's script as is.</summary>
    [Fact]
    public async Task TheRawViewportRead_HandsA200HtmlPageOnUnchecked()
    {
        _wire.Inject(WireFault.WrongContentType, RestWireServer.Get("/features/bounds"), "unused");
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        var raw = await provider.GetInBoundsRawJsonAsync(-39, -13, -38, -12);

        raw.Should().Be(WireStubs.HtmlErrorPage);
    }
}
