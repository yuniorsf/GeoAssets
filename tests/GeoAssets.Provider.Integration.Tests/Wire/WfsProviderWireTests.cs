using System.Globalization;
using System.Text.Json;
using System.Xml;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;
using WireMock.RequestBuilders;
using WireMock.Server;
using Xunit;

namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>
/// XD01-529 — the WFS provider (<c>wfs</c> plugin) over the wire against a WireMock OGC WFS 2.0 server: a deterministic
/// <c>GetCapabilities</c> document (XML) and <c>GetFeature</c> GeoJSON, the <c>BBOX</c> viewport request, the
/// <c>X-Tenant-Domain</c> header of a silo's entry (XD01-477), and each injected fault. The provider has no retry; a fault
/// surfaces as the <see cref="InvalidOperationException"/> <see cref="IProviderPlugin.CreateAsync"/> asks for, naming the
/// service, the operation and the kind of failure, the raw <see cref="HttpRequestException"/>, timeout,
/// <see cref="XmlException"/> or <see cref="JsonException"/> its inner one (XD01-545) — or the <see cref="InvalidDataException"/>
/// of an answer that is not what was asked for: an HTML page or an exception report as the capabilities, JSON that is not a
/// FeatureCollection (XD01-547); a caller's own cancellation as an <see cref="OperationCanceledException"/>.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Providers")]
public sealed class WfsProviderWireTests : IAsyncDisposable
{
    private const string Silo = "coelba.local";
    private const string WfsPath = "/wfs/";
    private const int HealthyPriority = 100;

    private const string Capabilities = """
        <?xml version="1.0" encoding="UTF-8"?>
        <wfs:WFS_Capabilities version="2.0.0" xmlns:wfs="http://www.opengis.net/wfs/2.0" xmlns:ows="http://www.opengis.net/ows/1.1">
          <ows:ServiceIdentification>
            <ows:Title>GeoAssets WFS</ows:Title>
          </ows:ServiceIdentification>
          <wfs:FeatureTypeList>
            <wfs:FeatureType>
              <wfs:Name>geoassets:feature</wfs:Name>
              <wfs:Title>GeoAssets features</wfs:Title>
              <wfs:DefaultCRS>urn:ogc:def:crs:EPSG::4326</wfs:DefaultCRS>
            </wfs:FeatureType>
            <wfs:FeatureType>
              <wfs:Name>coelba:poste</wfs:Name>
              <wfs:Title>Postes</wfs:Title>
            </wfs:FeatureType>
          </wfs:FeatureTypeList>
        </wfs:WFS_Capabilities>
        """;

    /// <summary>One external feature (heuristic mapping), one in GeoAssets' own format, one with an unreadable Point and one of
    /// a geometry type GeoAssets doesn't model.</summary>
    private const string Features = """
        {"type":"FeatureCollection","features":[
          {"type":"Feature","id":"coelba:poste.17","geometry":{"type":"Point","coordinates":[-38.5014,-12.9718]},
           "properties":{"NAME":"Poste 17","descripcion":"Concreto","ALTURA":11,"tipo":"DT","NOME":"Poste dezessete"}},
          {"type":"Feature","id":"p-own","geometry":{"type":"Point","coordinates":[-38.49,-12.96]},
           "properties":{"assetTypeId":"00000000-0000-0000-0000-000000000001","name":"Own pole","description":"","customAttributes":{}}},
          {"type":"Feature","id":"coelba:poste.18","geometry":{"type":"Point","coordinates":"?"},"properties":{"NOME":"Broken"}},
          {"type":"Feature","id":"coelba:poste.19","geometry":{"type":"Curve","coordinates":[]},"properties":{"NOME":"Curved"}}
        ]}
        """;

    private const string GmlFeatures = """
        <?xml version="1.0" encoding="UTF-8"?>
        <wfs:FeatureCollection xmlns:wfs="http://www.opengis.net/wfs/2.0" numberMatched="0" numberReturned="0"/>
        """;

    private readonly WireMockServer _server = WireMockServer.Start();
    private readonly ProviderHost _host = new();
    private ResettingFront? _front;

    public WfsProviderWireTests()
    {
        _server.Given(GetCapabilities()).AtPriority(HealthyPriority).RespondWith(WireStubs.Xml(Capabilities));
        _server.Given(GetFeature()).AtPriority(HealthyPriority).RespondWith(WireStubs.RawJson(Features));
    }

    public async ValueTask DisposeAsync()
    {
        _host.Dispose();
        if (_front is not null) await _front.DisposeAsync();
        _server.Stop();
        _server.Dispose();
    }

    private string Url => _front?.Url ?? _server.Url!;

    private static IRequestBuilder GetCapabilities() =>
        Request.Create().WithPath(WfsPath).UsingGet().WithParam("SERVICE", "WFS").WithParam("REQUEST", "GetCapabilities");

    private static IRequestBuilder GetFeature() =>
        Request.Create().WithPath(WfsPath).UsingGet().WithParam("SERVICE", "WFS").WithParam("REQUEST", "GetFeature");

    private Task<IAssetProvider> ConnectAsync(string? tenantDomain = null) =>
        _host.ConnectAsync("wfs", ("url", Url), ("typeName", "coelba:poste"), ("maxFeatures", "500"), ("tenantDomain", tenantDomain ?? string.Empty));

    // ── Healthy wire ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Connect_ReadsTheCapabilities_ThenLoadsTheTypesFeatures_SkippingAnUnreadableOne()
    {
        var provider = await ConnectAsync();

        _host.Log.Messages.Should().Contain("WFS connected: GeoAssets WFS v2.0.0 — 2 feature type(s) available");
        provider.GetAll().Select(f => f.Id).Should().BeEquivalentTo(["17", "p-own", "19"], "the WFS id's type prefix is stripped; the unreadable Point is skipped");
        provider.GetById("19")!.Geometry.Should().BeOfType<GeoRawGeometry>("a geometry type GeoAssets doesn't model is kept raw");
        var external = provider.GetById("17")!;
        external.Properties.Name.Should().Be("Poste 17");
        external.Properties.Description.Should().Be("Concreto");
        external.Properties.CustomAttributes.Should().Equal(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["ALTURA"] = "11", ["tipo"] = "DT" },
            "NAME/NOMBRE/NOME/TITLE/LABEL and DESCRIPTION/DESCRIPCION/ABSTRACT/NOTES are promoted, the first name found winning");
        provider.GetById("19")!.Properties.Name.Should().Be("Curved", "the Portuguese NOME names a feature too (XD01-547)");
        external.Geometry.Should().BeOfType<GeoPoint>().Which.Coordinates.Should().Equal(-38.5014, -12.9718);
        provider.GetById("p-own")!.Properties.Name.Should().Be("Own pole");

        var getFeature = _server.LogEntries.Single(e => string.Equals(e.Query("REQUEST"), "GetFeature", StringComparison.Ordinal));
        getFeature.Query("TYPENAMES").Should().Be("coelba:poste");
        getFeature.Query("COUNT").Should().Be("500");
        getFeature.Query("OUTPUTFORMAT").Should().Be("application/json");
        getFeature.Query("VERSION").Should().Be("2.0.0");
        _server.LogEntries.Should().HaveCount(2).And.OnlyContain(e => e.Header("X-Tenant-Domain") == null);
    }

    [Fact]
    public async Task ASilosEntry_SendsItsTenantDomain_OnEveryRequest()
    {
        var provider = await ConnectAsync(Silo);
        await provider.GetInBoundsAsync(-39, -13, -38, -12);

        _server.LogEntries.Should().HaveCount(3).And.OnlyContain(e => string.Equals(e.Header("X-Tenant-Domain"), Silo, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AViewport_IsALiveGetFeatureWithAnInvariantBbox()
    {
        var provider = await ConnectAsync();
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
        IReadOnlyList<Core.Models.GeoFeature> features;
        try
        {
            features = await provider.GetInBoundsAsync(-38.75, -13.5, -38.25, -12.5);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        features.Should().HaveCount(3);
        _server.LogEntries[^1].Query("BBOX").Should().Be("-38.75,-13.5,-38.25,-12.5,urn:ogc:def:crs:EPSG::4326");
    }

    // ── Faults ────────────────────────────────────────────────────────────────

    /// <summary>Each GetCapabilities fault, the raw exception it raises, and the kind of failure the translated message
    /// names (XD01-545).</summary>
    public static TheoryData<string, Type, string> CapabilitiesFaults => new()
    {
        { nameof(WireFault.TooManyRequests), typeof(HttpRequestException), "rate-limited (HTTP 429)" },
        { nameof(WireFault.BadGateway), typeof(HttpRequestException), "unavailable (HTTP 502)" },
        { nameof(WireFault.GatewayTimeout), typeof(HttpRequestException), "timed out (HTTP 504)" },
        { nameof(WireFault.SlowPastTimeout), typeof(TaskCanceledException), "timed out" },
        { nameof(WireFault.ConnectionReset), typeof(HttpRequestException), "unavailable" },
        { nameof(WireFault.TruncatedResponse), typeof(XmlException), "invalid response" },
        { nameof(WireFault.MalformedBody), typeof(XmlException), "invalid response" },
        { nameof(WireFault.WrongContentType), typeof(InvalidDataException), "invalid response" },
    };

    [Theory]
    [MemberData(nameof(CapabilitiesFaults))]
    public async Task AFaultOnGetCapabilities_FailsTheConnect_Translated_BeforeAnyGetFeature(string faultName, Type inner, string kind)
    {
        var fault = Enum.Parse<WireFault>(faultName);
        _host.UseClientTimeoutFor(fault);
        Inject(fault, GetCapabilities(), "REQUEST=GetCapabilities", Capabilities, "text/xml; charset=utf-8");

        var connect = () => ConnectAsync();

        var thrown = (await connect.Should().ThrowAsync<InvalidOperationException>()).Which;
        AssertTranslated(thrown, "GetCapabilities", kind, inner, fault);
        (await WireStubs.CountSentAsync(() => Sent("GetCapabilities"))).Should().Be(1, "the provider never retries");
        Sent("GetFeature").Should().Be(0);
    }

    /// <summary>Each GetFeature fault, the raw exception it raises, and the kind of failure the translated message names
    /// (XD01-545).</summary>
    public static TheoryData<string, Type, string> GetFeatureFaults => new()
    {
        { nameof(WireFault.TooManyRequests), typeof(HttpRequestException), "rate-limited (HTTP 429)" },
        { nameof(WireFault.BadGateway), typeof(HttpRequestException), "unavailable (HTTP 502)" },
        { nameof(WireFault.GatewayTimeout), typeof(HttpRequestException), "timed out (HTTP 504)" },
        { nameof(WireFault.SlowPastTimeout), typeof(TaskCanceledException), "timed out" },
        { nameof(WireFault.ConnectionReset), typeof(HttpRequestException), "unavailable" },
        { nameof(WireFault.TruncatedResponse), typeof(JsonException), "invalid response" },
        { nameof(WireFault.MalformedBody), typeof(JsonException), "invalid response" },
        { nameof(WireFault.WrongContentType), typeof(JsonException), "invalid response" },
    };

    [Theory]
    [MemberData(nameof(GetFeatureFaults))]
    public async Task AFaultOnTheInitialGetFeature_FailsTheConnect_Translated(string faultName, Type inner, string kind)
    {
        var fault = Enum.Parse<WireFault>(faultName);
        _host.UseClientTimeoutFor(fault);
        Inject(fault, GetFeature(), "REQUEST=GetFeature", Features, "application/json");

        var connect = () => ConnectAsync();

        var thrown = (await connect.Should().ThrowAsync<InvalidOperationException>()).Which;
        AssertTranslated(thrown, "GetFeature", kind, inner, fault);
        (await WireStubs.CountSentAsync(() => Sent("GetFeature"))).Should().Be(1);
    }

    [Theory]
    [MemberData(nameof(GetFeatureFaults))]
    public async Task AFaultOnAViewportGetFeature_IsTranslated(string faultName, Type inner, string kind)
    {
        var fault = Enum.Parse<WireFault>(faultName);
        _host.UseClientTimeoutFor(fault);
        Inject(fault, GetFeature().WithParam("BBOX"), "BBOX=", Features, "application/json");
        var provider = await ConnectAsync();

        var read = () => provider.GetInBoundsAsync(-39, -13, -38, -12);

        AssertTranslated((await read.Should().ThrowAsync<InvalidOperationException>()).Which, "GetFeature", kind, inner, fault);
        (await WireStubs.CountSentAsync(() => _server.LogEntries.Count(e => e.Query("BBOX") != null) + (_front?.ResetRequests.Count ?? 0))).Should().Be(1);
    }

    /// <summary>The cancellable viewport read the map's viewport pass makes (<c>GetInBoundsJsonAsync</c>): translated alike
    /// (XD01-545) — what the pass logs and skips.</summary>
    [Theory]
    [MemberData(nameof(GetFeatureFaults))]
    public async Task AFaultOnTheMapsViewportRead_IsTranslated(string faultName, Type inner, string kind)
    {
        var fault = Enum.Parse<WireFault>(faultName);
        _host.UseClientTimeoutFor(fault);
        Inject(fault, GetFeature().WithParam("BBOX"), "BBOX=", Features, "application/json");
        var provider = await ConnectAsync();

        var read = () => provider.GetInBoundsJsonAsync(new ViewportQuery(new BoundingBox(-39, -13, -38, -12), 14));

        AssertTranslated((await read.Should().ThrowAsync<InvalidOperationException>()).Which, "GetFeature", kind, inner, fault);
    }

    /// <summary>A caller cancelling its connect or a viewport read in flight: an <see cref="OperationCanceledException"/>,
    /// never translated (XD01-545).</summary>
    [Fact]
    public async Task ACallerCancellingTheConnect_SurfacesAsACancellation_NotTranslated()
    {
        Inject(WireFault.SlowPastTimeout, GetCapabilities(), "unused", Capabilities, "text/xml; charset=utf-8");
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var connect = () => _host.ConnectAsync("wfs", caller.Token, ("url", Url), ("typeName", "coelba:poste"));

        await connect.Should().ThrowAsync<OperationCanceledException>();
        caller.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public async Task ACallerCancellingAViewportRead_SurfacesAsACancellation_NotTranslated()
    {
        Inject(WireFault.SlowPastTimeout, GetFeature().WithParam("BBOX"), "unused", Features, "application/json");
        var provider = await ConnectAsync();
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var read = () => provider.GetInBoundsJsonAsync(new ViewportQuery(new BoundingBox(-39, -13, -38, -12), 14), caller.Token);

        await read.Should().ThrowAsync<OperationCanceledException>();
        caller.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public async Task AGetFeatureAnsweredInGml_FailsTheConnect_AsAnInvalidResponse()
    {
        _server.Given(GetFeature()).AtPriority(1).RespondWith(WireStubs.Xml(GmlFeatures));

        var connect = () => ConnectAsync();

        var thrown = (await connect.Should().ThrowAsync<InvalidOperationException>("the provider asks for and reads only GeoJSON")).Which;
        AssertTranslated(thrown, "GetFeature", "invalid response", typeof(JsonException), WireFault.MalformedBody);
    }

    /// <summary>A 200 HTML page (a proxy's or a login page) as the capabilities — even one that is well-formed XML labelled
    /// as XML — and an OGC exception report answered with 200: each fails the connect as an invalid response naming what it
    /// is, before any GetFeature (XD01-547), instead of connecting with no feature types.</summary>
    [Theory]
    [InlineData("text/html; charset=utf-8", WireStubs.HtmlErrorPage, "An HTML page (text/html) answered instead of WFS capabilities.")]
    [InlineData("application/xhtml+xml", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>Sign in</body></html>", "An HTML page (application/xhtml+xml) answered instead of WFS capabilities.")]
    [InlineData("text/xml", "<html><head><title>Sign in</title></head><body/></html>", "An HTML page answered instead of WFS capabilities.")]
    [InlineData("application/xml", """<ows:ExceptionReport xmlns:ows="http://www.opengis.net/ows/1.1" version="2.0.0"><ows:Exception exceptionCode="OperationNotSupported" locator="request"/></ows:ExceptionReport>""", "An OGC exception report (OperationNotSupported) answered instead of WFS capabilities.")]
    [InlineData("application/vnd.ogc.se_xml", """<ServiceExceptionReport version="1.2.0"><ServiceException>Service unavailable</ServiceException></ServiceExceptionReport>""", "An OGC exception report answered instead of WFS capabilities.")]
    [InlineData("text/xml", """<rss version="2.0"><channel/></rss>""", "A 'rss' document answered instead of WFS capabilities.")]
    public async Task AnAnswerThatIsNotWfsCapabilities_FailsTheConnect_AsAnInvalidResponse(string contentType, string body, string what)
    {
        _server.Given(GetCapabilities()).AtPriority(1).RespondWith(
            WireMock.ResponseBuilders.Response.Create().WithStatusCode(200).WithHeader("Content-Type", contentType).WithBody(body));

        var connect = () => ConnectAsync();

        var thrown = (await connect.Should().ThrowAsync<InvalidOperationException>()).Which;
        AssertTranslated(thrown, "GetCapabilities", "invalid response. " + what, typeof(InvalidDataException), WireFault.WrongContentType);
        Sent("GetFeature").Should().Be(0);
    }

    /// <summary>The media types real servers label capabilities with — GeoServer's and MapServer's <c>text/xml</c> and
    /// <c>application/xml</c>, OGC vendor types, charset parameters, a generic type or none: all accepted, the document
    /// itself being what is checked (XD01-547).</summary>
    [Theory]
    [InlineData("text/xml")]
    [InlineData("text/xml; charset=UTF-8")]
    [InlineData("application/xml")]
    [InlineData("application/xml;charset=utf-8")]
    [InlineData("application/vnd.ogc.wfs_xml")]
    [InlineData("application/vnd.ogc.wms_xml; charset=UTF-8")]
    [InlineData("text/plain")]
    [InlineData(null)]
    public async Task CapabilitiesOfAnyNonHtmlMediaType_Connect(string? contentType)
    {
        var response = WireMock.ResponseBuilders.Response.Create().WithStatusCode(200).WithBody(Capabilities);
        if (contentType is not null) response = response.WithHeader("Content-Type", contentType);
        _server.Given(GetCapabilities()).AtPriority(1).RespondWith(response);

        var provider = await ConnectAsync();

        _host.Log.Messages.Should().Contain("WFS connected: GeoAssets WFS v2.0.0 — 2 feature type(s) available");
        provider.GetAll().Should().HaveCount(3);
    }

    /// <summary>A GetFeature answer that is JSON but not a GeoJSON FeatureCollection — its root an array, or its
    /// <c>features</c> not an array — is an invalid response (XD01-547), not <see cref="JsonElement"/>'s raw
    /// <see cref="InvalidOperationException"/>.</summary>
    [Theory]
    [InlineData("""{"type":"FeatureCollection","features":{}}""", "The GeoJSON FeatureCollection's features is a JSON object, not an array.")]
    [InlineData("""{"type":"FeatureCollection","features":"none"}""", "The GeoJSON FeatureCollection's features is a JSON string, not an array.")]
    [InlineData("""{"type":"FeatureCollection","features":null}""", "The GeoJSON FeatureCollection's features is a JSON null, not an array.")]
    [InlineData("""[]""", "A JSON array answered instead of a GeoJSON FeatureCollection.")]
    public async Task AGetFeatureThatIsNotAFeatureCollection_FailsTheConnect_AsAnInvalidResponse(string body, string what)
    {
        _server.Given(GetFeature()).AtPriority(1).RespondWith(WireStubs.RawJson(body));

        var connect = () => ConnectAsync();

        var thrown = (await connect.Should().ThrowAsync<InvalidOperationException>()).Which;
        AssertTranslated(thrown, "GetFeature", "invalid response. " + what, typeof(InvalidDataException), WireFault.MalformedBody);
    }

    /// <summary>The media types real servers label GeoJSON with — with a charset, GeoJSON's own, a <c>subtype</c>
    /// parameter: all read (XD01-547).</summary>
    [Theory]
    [InlineData("application/json")]
    [InlineData("application/json;charset=UTF-8")]
    [InlineData("application/geo+json; charset=utf-8")]
    [InlineData("application/json; subtype=geojson")]
    public async Task GetFeatureOfAnyJsonMediaType_IsRead(string contentType)
    {
        _server.Given(GetFeature()).AtPriority(1).RespondWith(
            WireMock.ResponseBuilders.Response.Create().WithStatusCode(200).WithHeader("Content-Type", contentType).WithBody(Features));

        var provider = await ConnectAsync();

        provider.GetAll().Should().HaveCount(3);
    }

    [Fact]
    public async Task CapabilitiesOfAnotherWfsVersion_StillConnect_WithNoFeatureTypes()
    {
        _server.Given(GetCapabilities()).AtPriority(1).RespondWith(WireStubs.Xml("""
            <WFS_Capabilities version="1.1.0" xmlns="http://www.opengis.net/wfs"><FeatureTypeList><FeatureType><Name>a</Name></FeatureType></FeatureTypeList></WFS_Capabilities>
            """));

        var provider = await ConnectAsync();

        _host.Log.Messages.Should().Contain("WFS connected:  v1.1.0 — 0 feature type(s) available");
        provider.GetAll().Should().HaveCount(3, "the type is asked for whether the capabilities list it or not");
    }

    private void Inject(WireFault fault, IRequestBuilder request, string resetQueryPart, string okBody, string okContentType)
    {
        if (fault == WireFault.ConnectionReset)
        {
            _front = new ResettingFront(_server.Url!, line => line.Contains(resetQueryPart, StringComparison.Ordinal));
            return;
        }

        _server.Given(request).AtPriority(1).RespondWith(WireStubs.Fault(fault, okBody, okContentType));
    }

    private void AssertTranslated(InvalidOperationException thrown, string operation, string kind, Type inner, WireFault fault)
    {
        thrown.Should().BeOfType<InvalidOperationException>();
        thrown.Message.Should().StartWith($"The WFS service at {Url}/wfs/ failed {operation}: {kind}");
        thrown.InnerException.Should().BeAssignableTo(inner);
        if (fault == WireFault.SlowPastTimeout)
            thrown.InnerException!.InnerException.Should().BeOfType<TimeoutException>("the client's own timeout, not a caller's cancellation");
    }

    private int Sent(string operation) =>
        _server.LogEntries.Count(e => string.Equals(e.Query("REQUEST"), operation, StringComparison.Ordinal))
        + (_front?.ResetRequests.Count(line => line.Contains("REQUEST=" + operation, StringComparison.Ordinal)) ?? 0);
}
