using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using FluentAssertions;
using GeoAssets.Observability.Integration.Tests.Hosts;
using GeoAssets.Testing.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Yarp.ReverseProxy.Forwarder;

namespace GeoAssets.Observability.Integration.Tests.Metrics;

/// <summary>
/// XD01-530: the gateway's rate-limit instruments (XD01-393, XD01-398) as its real meter provider exports them — names, units,
/// tag sets and values — when callers run over tiny token buckets. The names are what the dashboards and
/// <c>docs/perf/gateway-rate-limits.md</c> read. A TestServer has no client address, so an anonymous caller's bucket is
/// <c>unresolved</c>; a token is only decoded (no <c>AzureAdCiam</c> tenant configured), so its subject keys as <c>unvalidated</c>.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Observability")]
public sealed class GatewayRateLimitMetricsTests
{
    private const string RateLimited = "geoassets.gateway.rate_limited";
    private const string Partition = "geoassets.gateway.rate_limit_partition";
    private const string ApiPath = "/api/geoassets/features";
    private const string TilesPath = "/wms?SERVICE=WMS&REQUEST=GetMap";

    private static readonly Uri Backend = new("http://backend.test");

    private static readonly Dictionary<string, string?> TinyBuckets = new(StringComparer.Ordinal)
    {
        ["RateLimiting:Api:TokenLimit"] = "2",
        ["RateLimiting:Api:TokensPerPeriod"] = "1",
        ["RateLimiting:Api:ReplenishmentPeriodSeconds"] = "3600",
        ["RateLimiting:Tiles:TokenLimit"] = "1",
        ["RateLimiting:Tiles:TokensPerPeriod"] = "1",
        ["RateLimiting:Tiles:ReplenishmentPeriodSeconds"] = "3600",
    };

    [Fact]
    public async Task CallersOverTheirBuckets_AreCountedRateLimitedByPolicy_AndEveryRequestByPartitionSourceAndValidation()
    {
        await using var gateway = GatewayTelemetryHost.Start(
            Backend, Backend, TinyBuckets, services => services.AddSingleton<IForwarderHttpClientFactory, AnsweringForwarderClientFactory>());
        using var client = gateway.CreateClient();
        var subjectToken = UnsignedToken("""{"oid":"tiles-user"}""");

        var anonymousApi = await BurstAsync(client, ApiPath, 3, token: null);
        var subjectTiles = await BurstAsync(client, TilesPath, 2, subjectToken);
        var subjectApi = await BurstAsync(client, ApiPath, 1, subjectToken);

        anonymousApi.Should().Equal(HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests);
        subjectTiles.Should().Equal(HttpStatusCode.OK, HttpStatusCode.TooManyRequests);
        subjectApi.Should().Equal([HttpStatusCode.OK], "the subject's api bucket is its own, apart from its tiles bucket and the anonymous one");

        TelemetryCapture.Flush(gateway.Services);
        var telemetry = gateway.Telemetry;

        var rejected = telemetry.Latest(RateLimited);
        rejected.Should().NotBeNull("the gateway's meter is exported by its pipeline");
        rejected!.Unit.Should().Be("{requests}");
        rejected.MeterName.Should().Be("GeoAssets.Gateway");
        telemetry.Readings(RateLimited).Select(r => (string.Join(',', r.TagPairs), r.Value)).Should().BeEquivalentTo(
        [
            ("policy=api", 1d),
            ("policy=tiles", 1d),
        ]);

        var partitions = telemetry.Latest(Partition);
        partitions.Should().NotBeNull();
        partitions!.Unit.Should().Be("{requests}");
        partitions.MeterName.Should().Be("GeoAssets.Gateway");
        telemetry.Readings(Partition).Select(r => (string.Join(',', r.TagPairs), r.Value)).Should().BeEquivalentTo(
        [
            ("policy=api,source=unresolved,validation=absent", 3d),
            ("policy=tiles,source=sub,validation=unvalidated", 2d),
            ("policy=api,source=sub,validation=unvalidated", 1d),
        ]);
    }

    private static async Task<IReadOnlyList<HttpStatusCode>> BurstAsync(HttpClient client, string path, int count, string? token)
    {
        var statuses = new List<HttpStatusCode>(count);
        for (var i = 0; i < count; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
            if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(request);
            statuses.Add(response.StatusCode);
        }

        return statuses;
    }

    /// <summary>An unsigned JWT (<c>alg: none</c>) carrying <paramref name="payloadJson"/>: decoded, never validated, by a gateway without a CIAM tenant.</summary>
    private static string UnsignedToken(string payloadJson) =>
        $"{Base64Url.EncodeToString(Encoding.UTF8.GetBytes("""{"alg":"none","typ":"JWT"}"""))}.{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payloadJson))}.";
}
