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
/// <c>features/bounds</c> pages, a feature by id) and how each injected fault surfaces at its boundary: a connect's and a
/// viewport read's transport, timeout and parse failures as the <see cref="InvalidOperationException"/> the plugin contract
/// asks for (<see cref="Core.Interfaces.IProviderPlugin.CreateAsync"/>), naming the server and the kind of failure, the raw
/// exception its inner one (XD01-545); a caller's own cancellation as an <see cref="OperationCanceledException"/>.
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

    /// <summary>Each fault, the raw exception it raises on the wire, its status, and the kind of failure the translated
    /// message names (XD01-545).</summary>
    public static TheoryData<string, Type, HttpStatusCode?, string> Faults => new()
    {
        { nameof(WireFault.TooManyRequests), typeof(HttpRequestException), HttpStatusCode.TooManyRequests, "rate-limited (HTTP 429)" },
        { nameof(WireFault.BadGateway), typeof(HttpRequestException), HttpStatusCode.BadGateway, "unavailable (HTTP 502)" },
        { nameof(WireFault.GatewayTimeout), typeof(HttpRequestException), HttpStatusCode.GatewayTimeout, "timed out (HTTP 504)" },
        { nameof(WireFault.SlowPastTimeout), typeof(TaskCanceledException), null, "timed out" },
        { nameof(WireFault.ConnectionReset), typeof(HttpRequestException), null, "unavailable" },
        { nameof(WireFault.TruncatedResponse), typeof(JsonException), null, "invalid response" },
        { nameof(WireFault.MalformedBody), typeof(JsonException), null, "invalid response" },
        { nameof(WireFault.WrongContentType), typeof(JsonException), null, "invalid response" },
    };

    /// <summary>
    /// The connect (<c>rest</c> plugin's <c>CreateAsync</c>): any fault on the catalog read fails it with an
    /// <see cref="InvalidOperationException"/> naming the server and the kind of failure, the raw transport or parser
    /// exception its inner one (XD01-545) — once, with no retry (a 429's <c>Retry-After</c> is not honoured).
    /// </summary>
    [Theory]
    [MemberData(nameof(Faults))]
    public async Task AFaultOnTheCatalogRead_FailsTheConnect_Translated_AndNoRetry(string faultName, Type inner, HttpStatusCode? status, string kind)
    {
        var fault = Enum.Parse<WireFault>(faultName);
        _host.UseClientTimeoutFor(fault);
        _wire.Inject(fault, RestWireServer.Get("/features"), $"GET {RestWireServer.ApiPath}/features ",
            JsonSerializer.Serialize(new[] { RestWireServer.Pole("p1", "Pole 1") }, Core.Services.GeoJsonSerializer.Options));

        var connect = () => _host.ConnectRestAsync(_wire.ApiBase);

        var thrown = (await connect.Should().ThrowAsync<InvalidOperationException>()).Which;
        AssertTranslated(thrown, "Could not connect to the GeoAssets server at " + _wire.ApiBase, kind, inner, status, fault);
        (await WireStubs.CountSentAsync(() => _wire.Sent("GET", "/features"))).Should().Be(1, "the provider never retries");
    }

    /// <summary>A caller cancelling its connect while the catalog read is in flight: an <see cref="OperationCanceledException"/>,
    /// never translated (XD01-545).</summary>
    [Fact]
    public async Task ACallerCancellingTheConnect_SurfacesAsACancellation_NotTranslated()
    {
        _wire.Inject(WireFault.SlowPastTimeout, RestWireServer.Get("/features"), "unused", "[]");
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var connect = () => _host.ConnectRestAsync(_wire.ApiBase, ct: caller.Token);

        await connect.Should().ThrowAsync<OperationCanceledException>();
        caller.IsCancellationRequested.Should().BeTrue();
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

    /// <summary>A viewport page (<c>GetInBoundsJsonAsync</c>): any fault is an <see cref="InvalidOperationException"/>
    /// naming the server and the kind of failure, the raw exception its inner one (XD01-545) — what the map's viewport pass
    /// logs and skips.</summary>
    [Theory]
    [MemberData(nameof(Faults))]
    public async Task AFaultOnAViewportPage_IsTranslated(string faultName, Type inner, HttpStatusCode? status, string kind)
    {
        var fault = Enum.Parse<WireFault>(faultName);
        _host.UseClientTimeoutFor(fault);
        _wire.Inject(fault, RestWireServer.Get("/features/bounds"), $"GET {RestWireServer.ApiPath}/features/bounds",
            JsonSerializer.Serialize(new[] { RestWireServer.Pole("p1", "Pole 1") }, Core.Services.GeoJsonSerializer.Options));
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        var read = () => provider.GetInBoundsJsonAsync(new ViewportQuery(new BoundingBox(-39, -13, -38, -12), 14));

        var thrown = (await read.Should().ThrowAsync<InvalidOperationException>()).Which;
        AssertTranslated(thrown, "Could not load the features in view from the GeoAssets server at " + _wire.ApiBase, kind, inner, status, fault);
        (await WireStubs.CountSentAsync(() => _wire.Sent("GET", "/features/bounds"))).Should().Be(1);
    }

    /// <summary>Each fault on the raw viewport read: the transport and timeout ones as on a parsed page, and a body that is
    /// an HTML page, garbage or cut off mid-document refused unparsed (XD01-547) — an <see cref="InvalidDataException"/>.</summary>
    public static TheoryData<string, Type, HttpStatusCode?, string> RawFaults => new()
    {
        { nameof(WireFault.TooManyRequests), typeof(HttpRequestException), HttpStatusCode.TooManyRequests, "rate-limited (HTTP 429)" },
        { nameof(WireFault.BadGateway), typeof(HttpRequestException), HttpStatusCode.BadGateway, "unavailable (HTTP 502)" },
        { nameof(WireFault.GatewayTimeout), typeof(HttpRequestException), HttpStatusCode.GatewayTimeout, "timed out (HTTP 504)" },
        { nameof(WireFault.SlowPastTimeout), typeof(TaskCanceledException), null, "timed out" },
        { nameof(WireFault.ConnectionReset), typeof(HttpRequestException), null, "unavailable" },
        { nameof(WireFault.TruncatedResponse), typeof(InvalidDataException), null, "invalid response" },
        { nameof(WireFault.MalformedBody), typeof(InvalidDataException), null, "invalid response" },
        { nameof(WireFault.WrongContentType), typeof(InvalidDataException), null, "invalid response" },
    };

    /// <summary>The raw viewport read the map prefers (<c>GetInBoundsRawJsonChunksAsync</c>): a transport or timeout fault is
    /// translated the same way (XD01-545), and its body, handed on unparsed, is first checked to be a JSON array (XD01-547) —
    /// so a fault never reaches the map's script, and the map's viewport pass logs and skips the entry.</summary>
    [Theory]
    [MemberData(nameof(RawFaults))]
    public async Task AFaultOnARawViewportChunk_IsTranslated(string faultName, Type inner, HttpStatusCode? status, string kind)
    {
        var fault = Enum.Parse<WireFault>(faultName);
        _host.UseClientTimeoutFor(fault);
        _wire.Inject(fault, RestWireServer.Get("/features/bounds"), $"GET {RestWireServer.ApiPath}/features/bounds",
            JsonSerializer.Serialize(new[] { RestWireServer.Pole("p1", "Pole 1") }, Core.Services.GeoJsonSerializer.Options));
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        var read = async () =>
        {
            await foreach (var _ in provider.GetInBoundsRawJsonChunksAsync(new ViewportQuery(new BoundingBox(-39, -13, -38, -12), 14)))
            {
            }
        };

        var thrown = (await read.Should().ThrowAsync<InvalidOperationException>()).Which;
        AssertTranslated(thrown, "Could not load the features in view from the GeoAssets server at " + _wire.ApiBase, kind, inner, status, fault);
    }

    /// <summary>A caller (the map superseding its pass) cancelling a viewport read in flight: an
    /// <see cref="OperationCanceledException"/>, never translated (XD01-545).</summary>
    [Fact]
    public async Task ACallerCancellingAViewportRead_SurfacesAsACancellation_NotTranslated()
    {
        _wire.Inject(WireFault.SlowPastTimeout, RestWireServer.Get("/features/bounds"), "unused", "[]");
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var read = () => provider.GetInBoundsJsonAsync(new ViewportQuery(new BoundingBox(-39, -13, -38, -12), 14), caller.Token);

        await read.Should().ThrowAsync<OperationCanceledException>();
        caller.IsCancellationRequested.Should().BeTrue();
    }

    [Fact]
    public async Task AViewportPageThatIsNotAnArray_IsRefusedAsAnInvalidResponse()
    {
        _wire.On(RestWireServer.Get("/features/bounds"), WireStubs.RawJson("""{"type":"FeatureCollection","features":[]}"""));
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        var read = () => provider.GetInBoundsJsonAsync(new ViewportQuery(new BoundingBox(-39, -13, -38, -12)));

        var thrown = (await read.Should().ThrowAsync<InvalidOperationException>()).Which;
        thrown.Message.Should().Contain("invalid response");
        thrown.InnerException.Should().BeOfType<InvalidDataException>();
    }

    /// <summary>A 200 HTML page (a proxy's or a login page) as a raw viewport page: refused as an invalid response naming
    /// the server, never handed to the map's script (XD01-547).</summary>
    [Fact]
    public async Task TheRawViewportRead_RefusesA200HtmlPage_AsAnInvalidResponse()
    {
        _wire.Inject(WireFault.WrongContentType, RestWireServer.Get("/features/bounds"), "unused");
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        var read = () => provider.GetInBoundsRawJsonAsync(-39, -13, -38, -12);

        var thrown = (await read.Should().ThrowAsync<InvalidOperationException>()).Which;
        AssertTranslated(thrown, "Could not load the features in view from the GeoAssets server at " + _wire.ApiBase,
            "invalid response", typeof(InvalidDataException), null, WireFault.WrongContentType);
        thrown.InnerException!.Message.Should().Be("An HTML page (text/html), not the JSON array of features expected.");
    }

    /// <summary>A JSON body that is not an array — the kernel's <c>features/bounds</c> is one — is refused unparsed too
    /// (XD01-547), as the parsed read refuses it.</summary>
    [Theory]
    [InlineData("""{"type":"FeatureCollection","features":[]}""")]
    [InlineData("")]
    [InlineData("null")]
    public async Task ARawViewportPageThatIsNotAnArray_IsRefusedAsAnInvalidResponse(string body)
    {
        _wire.On(RestWireServer.Get("/features/bounds"), WireStubs.RawJson(body));
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        var read = () => provider.GetInBoundsRawJsonAsync(-39, -13, -38, -12);

        var thrown = (await read.Should().ThrowAsync<InvalidOperationException>()).Which;
        thrown.Message.Should().Contain(": invalid response");
        thrown.InnerException.Should().BeOfType<InvalidDataException>();
    }

    /// <summary>The media types a server labels a JSON page with — with or without a charset, a GeoJSON or a generic type,
    /// or none — and a byte-order mark or whitespace around the array: all handed on (XD01-547 refuses only HTML and what
    /// is not an array).</summary>
    [Theory]
    [InlineData("application/json; charset=utf-8")]
    [InlineData("application/json")]
    [InlineData("application/json;charset=UTF-8")]
    [InlineData("application/geo+json")]
    [InlineData("text/plain; charset=utf-8")]
    [InlineData(null)]
    public async Task ARawViewportPage_OfAnyNonHtmlMediaType_IsHandedOn(string? contentType)
    {
        const string body = "\uFEFF \n[{\"id\":\"p1\"}]\r\n";
        var response = WireMock.ResponseBuilders.Response.Create().WithStatusCode(200).WithBody(body);
        if (contentType is not null) response = response.WithHeader("Content-Type", contentType);
        _wire.On(RestWireServer.Get("/features/bounds"), response);
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        var raw = await provider.GetInBoundsRawJsonAsync(-39, -13, -38, -12);

        raw.Should().Contain("[{\"id\":\"p1\"}]");
    }

    /// <summary>
    /// A raw viewport page cut off mid-document yet still ending in <c>]</c>, framed by the server as complete — what a
    /// connection-close-delimited answer or a proxy re-framing a cut upstream body hands on — and the other malformed
    /// bodies whose first and last characters are <c>[</c> and <c>]</c>: refused as the translated invalid response
    /// (XD01-587), never handed to the map's script, which would fail outside the map's per-entry catch.
    /// </summary>
    [Theory]
    [InlineData("cut after a feature's coordinates")]
    [InlineData("cut after a nested array")]
    [InlineData("an extra closing bracket")]
    [InlineData("a trailing comma")]
    [InlineData("content after the array")]
    public async Task ARawViewportPage_CutOffOrMalformed_ButEndingInABracket_IsRefusedAsAnInvalidResponse(string kind)
    {
        var whole = JsonSerializer.Serialize(new[] { RestWireServer.Pole("p1", "Pole 1"), RestWireServer.Pole("p2", "Pole 2") },
            Core.Services.GeoJsonSerializer.Options);
        var body = kind switch
        {
            "cut after a feature's coordinates" => whole[..(whole.IndexOf(']', StringComparison.Ordinal) + 1)],
            "cut after a nested array" => "[[-38.5,-12.97],[-38.6,-12.98]",
            "an extra closing bracket" => whole + "]",
            "a trailing comma" => "[{\"id\":\"p1\"},]",
            _ => "[{\"id\":\"p1\"}] [{\"id\":\"p2\"}]",
        };
        body.Should().StartWith("[").And.EndWith("]", "what XD01-547's first/last character check let through");
        _wire.On(RestWireServer.Get("/features/bounds"), WireStubs.RawJson(body));
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        var read = async () =>
        {
            await foreach (var _ in provider.GetInBoundsRawJsonChunksAsync(new ViewportQuery(new BoundingBox(-39, -13, -38, -12), 14)))
            {
            }
        };

        var thrown = (await read.Should().ThrowAsync<InvalidOperationException>()).Which;
        AssertTranslated(thrown, "Could not load the features in view from the GeoAssets server at " + _wire.ApiBase,
            "invalid response", typeof(InvalidDataException), null, WireFault.MalformedBody);
        thrown.InnerException!.Message.Should().StartWith("Not the JSON array of features expected");
    }

    /// <summary>A page whose declared charset is not UTF-8 is decoded with it, as before (XD01-587 reads the bytes to
    /// check them).</summary>
    [Fact]
    public async Task ARawViewportPage_InADeclaredCharset_IsDecodedWithIt()
    {
        var latin1 = System.Text.Encoding.Latin1.GetBytes("[{\"id\":\"p1\",\"properties\":{\"name\":\"Poste São João\"}}]");
        _wire.On(RestWireServer.Get("/features/bounds"), WireMock.ResponseBuilders.Response.Create()
            .WithStatusCode(200).WithHeader("Content-Type", "application/json; charset=ISO-8859-1").WithBody(latin1));
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        var raw = await provider.GetInBoundsRawJsonAsync(-39, -13, -38, -12);

        raw.Should().Be("[{\"id\":\"p1\",\"properties\":{\"name\":\"Poste São João\"}}]");
    }

    /// <summary>A page in a charset the client doesn't know is an invalid response (XD01-587), not the decoder's raw
    /// exception escaping the translation.</summary>
    [Fact]
    public async Task ARawViewportPage_InAnUnknownCharset_IsRefusedAsAnInvalidResponse()
    {
        _wire.On(RestWireServer.Get("/features/bounds"), WireMock.ResponseBuilders.Response.Create()
            .WithStatusCode(200).WithHeader("Content-Type", "application/json; charset=x-no-such-charset").WithBody("[]"));
        using var provider = await _host.ConnectRestAsync(_wire.ApiBase);

        var read = () => provider.GetInBoundsRawJsonAsync(-39, -13, -38, -12);

        var thrown = (await read.Should().ThrowAsync<InvalidOperationException>()).Which;
        thrown.Message.Should().Contain(": invalid response");
        thrown.InnerException!.Message.Should().Be("An unknown character set (x-no-such-charset), not the JSON array of features expected.");
    }

    private static void AssertTranslated(InvalidOperationException thrown, string subject, string kind, Type inner, HttpStatusCode? status, WireFault fault)
    {
        thrown.Should().BeOfType<InvalidOperationException>();
        thrown.Message.Should().StartWith(subject).And.Contain(": " + kind);
        thrown.InnerException.Should().BeAssignableTo(inner);
        (thrown.InnerException as HttpRequestException)?.StatusCode.Should().Be(status);
        if (fault == WireFault.SlowPastTimeout)
            thrown.InnerException!.InnerException.Should().BeOfType<TimeoutException>("the client's own timeout, not a caller's cancellation");
    }
}
