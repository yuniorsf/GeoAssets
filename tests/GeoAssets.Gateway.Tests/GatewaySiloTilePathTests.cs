using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using FluentAssertions;
using Xunit;

namespace GeoAssets.Gateway.Tests;

/// <summary>
/// XD01-483: the silos' tile path routes — <c>/silos/{tenantDomain}/tiles/**</c> reaches that silo's <c>/tiles/**</c> with
/// the prefix removed and sent as <c>X-Forwarded-Prefix</c> by the gateway (a caller's is overwritten here and dropped on
/// every other route), the bearer forwarded untouched, under the <c>tiles</c> rate-limit policy and the gateway's CORS; any
/// other <c>/silos/**</c> path is the gateway's own 404 — through the gateway's own <c>Program</c> in front of real
/// loopback backends: the shared kernel and two silos.
/// </summary>
public sealed class GatewaySiloTilePathTests : IAsyncLifetime
{
    private const string Coelba = "coelba.local";
    private const string Cemar = "cemar.local";

    private RecordingBackend _kernel = null!;
    private RecordingBackend _coelba = null!;
    private RecordingBackend _cemar = null!;

    public async Task InitializeAsync()
    {
        _kernel = await RecordingBackend.StartAsync("kernel");
        _coelba = await RecordingBackend.StartAsync("coelba", context =>
        {
            context.Response.Headers["Access-Control-Allow-Origin"] = "*";
            return Task.CompletedTask;
        });
        _cemar = await RecordingBackend.StartAsync("cemar");
    }

    public async Task DisposeAsync()
    {
        await _kernel.DisposeAsync();
        await _coelba.DisposeAsync();
        await _cemar.DisposeAsync();
    }

    private GatewayFactory Gateway(params (string Key, string Value)[] more)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [$"Destinations:GeoAssets:Silos:{Coelba}"] = _coelba.Address,
            [$"Destinations:GeoAssets:Silos:{Cemar}"] = _cemar.Address,
        };
        foreach (var (key, value) in more) settings[key] = value;
        return GatewayFactory.For(_kernel, _kernel, settings);
    }

    private static Uri Relative(string path) => new(path, UriKind.Relative);

    private static async Task<string> BackendOf(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["backend"]!.GetValue<string>();

    // ── Routing ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("/tiles/style.json", "")]
    [InlineData("/tiles/style.json", "?layers=assets")]
    [InlineData("/tiles/assets/0123456789ab-0a1b2c3d-0.7/8/94/146.mvt", "")]
    [InlineData("/tiles/assets/0123456789ab-0a1b2c3d-0.7/12/1515/2335.png", "")]
    [InlineData("/tiles/sources/basemap/b45e00010a1b2c3d/8/94/146.mvt", "")]
    public async Task ASiloTilePath_ReachesThatSilo_PrefixRemovedAndForwarded_WithTheCallersBearerAndAcceptEncoding(string tilePath, string query)
    {
        await using var factory = Gateway();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, Relative($"/silos/{Coelba}{tilePath}{query}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        request.Headers.AcceptEncoding.ParseAdd("gzip");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await BackendOf(response)).Should().Be("coelba");
        var seen = _coelba.Requests.Should().ContainSingle().Subject;
        seen.Path.Should().Be(tilePath);
        seen.Query.Should().Be(query);
        seen.Header("X-Forwarded-Prefix").Should().Be($"/silos/{Coelba}");
        seen.Header("X-Forwarded-Host").Should().Be("localhost");
        seen.Header("X-Forwarded-Proto").Should().Be("http");
        seen.Header("Authorization").Should().Be("Bearer caller-token", "the gateway authorizes nothing and forwards the token untouched");
        seen.Header("Accept-Encoding").Should().Contain("gzip");
        _kernel.Requests.Should().BeEmpty();
        _cemar.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task EachSilosPath_ReachesItsOwnSilo_WhateverXTenantDomainSays_AndTheDomainMatchesIgnoringCase()
    {
        await using var factory = Gateway();
        using var client = factory.CreateClient();
        using var cemar = new HttpRequestMessage(HttpMethod.Get, Relative($"/silos/{Cemar}/tiles/style.json"));
        cemar.Headers.Add("X-Tenant-Domain", Coelba);

        using var cemarResponse = await client.SendAsync(cemar);
        using var upperCase = await client.GetAsync(Relative("/silos/COELBA.LOCAL/tiles/style.json"));

        (await BackendOf(cemarResponse)).Should().Be("cemar", "the path names the silo; the header can't move a path route");
        (await BackendOf(upperCase)).Should().Be("coelba");
        _coelba.Requests.Should().ContainSingle().Which.Header("X-Forwarded-Prefix").Should().Be($"/silos/{Coelba}", "the prefix is the configured domain");
        _cemar.Requests.Should().ContainSingle().Which.Header("X-Forwarded-Prefix").Should().Be($"/silos/{Cemar}");
        _kernel.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("/silos/unknown.local/tiles/style.json")]
    [InlineData("/silos/unknown.local/tiles/assets/v/8/94/146.mvt")]
    [InlineData("/silos/coelba.local/api/identity/me")]
    [InlineData("/silos/coelba.local/wms")]
    [InlineData("/silos/coelba.local/style.json")]
    [InlineData("/silos/coelba.local")]
    [InlineData("/silos/tiles/style.json")]
    [InlineData("/silos")]
    public async Task AnyOtherSilosPath_Is404AtTheGateway_AndReachesNoBackend(string path)
    {
        await using var factory = Gateway();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, Relative(path));
        request.Headers.Add("X-Tenant-Domain", Coelba);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _kernel.Requests.Should().BeEmpty("an unknown silo never falls through to the kernel");
        _coelba.Requests.Should().BeEmpty();
        _cemar.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutSilos_EverySilosPath_Is404()
    {
        await using var factory = GatewayFactory.For(_kernel, _kernel);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Relative($"/silos/{Coelba}/tiles/style.json"));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _kernel.Requests.Should().BeEmpty();
    }

    // ── X-Forwarded-Prefix ────────────────────────────────────────────────────

    [Fact]
    public async Task ACallersXForwardedPrefix_IsOverwritten_OnASiloTilePath()
    {
        await using var factory = Gateway();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, Relative($"/silos/{Coelba}/tiles/style.json"));
        request.Headers.Add("X-Forwarded-Prefix", ["/silos/cemar.local", "/evil"]);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _coelba.Requests.Should().ContainSingle().Which.Header("X-Forwarded-Prefix").Should().Be($"/silos/{Coelba}");
    }

    [Theory]
    [InlineData("/tiles/style.json", null)]
    [InlineData("/tiles/style.json", Coelba)]
    [InlineData("/tiles/assets/v/8/94/146.mvt", null)]
    [InlineData("/wms", null)]
    [InlineData("/wfs", Coelba)]
    [InlineData("/api/identity/me", null)]
    [InlineData("/api/geoassets/features", Coelba)]
    [InlineData("/api/v/neutral-operator/workflow/service-orders/o1", null, "/api/workflow/service-orders/o1")]
    public async Task ACallersXForwardedPrefix_IsDropped_OnEveryOtherRoute(string path, string? tenantDomain, string? forwardedPath = null)
    {
        await using var factory = Gateway();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, Relative(path));
        request.Headers.Add("X-Forwarded-Prefix", $"/silos/{Cemar}");
        if (tenantDomain is not null) request.Headers.Add("X-Tenant-Domain", tenantDomain);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var seen = _kernel.Requests.Concat(_coelba.Requests).Should().ContainSingle().Subject;
        seen.Path.Should().Be(forwardedPath ?? path);
        seen.Headers.Should().NotContainKey("X-Forwarded-Prefix", "only the gateway names a prefix, and these routes have none");
        _cemar.Requests.Should().BeEmpty();
    }

    // ── Rate limiting ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ASiloTilePath_SpendsTheTilesBucket_NotTheApis()
    {
        await using var factory = Gateway(
            ("RateLimiting:Tiles:TokenLimit", "1"), ("RateLimiting:Tiles:TokensPerPeriod", "1"), ("RateLimiting:Tiles:ReplenishmentPeriodSeconds", "3600"),
            ("RateLimiting:Api:TokenLimit", "1"), ("RateLimiting:Api:TokensPerPeriod", "1"), ("RateLimiting:Api:ReplenishmentPeriodSeconds", "3600"));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "t");

        using var first = await client.GetAsync(Relative($"/silos/{Coelba}/tiles/style.json"));
        using var kernelTile = await client.GetAsync(Relative("/tiles/style.json"));
        using var api = await client.GetAsync(Relative("/api/identity/me"));

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        kernelTile.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "the silo's tile request spent the caller's tiles bucket");
        JsonNode.Parse(await kernelTile.Content.ReadAsStringAsync())!["policy"]!.GetValue<string>().Should().Be("tiles");
        api.StatusCode.Should().Be(HttpStatusCode.OK, "the api bucket is untouched");
    }

    // ── CORS ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task APreflight_ForASiloTilePath_IsAnsweredAtTheGateway_AndNoBackendIsCalled()
    {
        await using var factory = Gateway();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, Relative($"/silos/{Coelba}/tiles/style.json"));
        request.Headers.Add("Origin", GatewayFactory.WebOrigin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(GatewayFactory.WebOrigin);
        response.Headers.GetValues("Access-Control-Allow-Headers").Single().Should().ContainEquivalentOf("authorization");
        _kernel.Requests.Should().BeEmpty();
        _coelba.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ASiloTileResponse_CarriesOnlyTheGatewaysAllowOrigin_AndAnUnknownSilos404CarriesItToo()
    {
        await using var factory = Gateway();
        using var client = factory.CreateClient();
        using var tile = new HttpRequestMessage(HttpMethod.Get, Relative($"/silos/{Coelba}/tiles/style.json"));
        tile.Headers.Add("Origin", GatewayFactory.WebOrigin);
        using var unknown = new HttpRequestMessage(HttpMethod.Get, Relative("/silos/unknown.local/tiles/style.json"));
        unknown.Headers.Add("Origin", GatewayFactory.WebOrigin);

        using var tileResponse = await client.SendAsync(tile);
        using var unknownResponse = await client.SendAsync(unknown);

        tileResponse.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(GatewayFactory.WebOrigin);
        unknownResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        unknownResponse.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal([GatewayFactory.WebOrigin], "the browser can read the 404");
    }
}
