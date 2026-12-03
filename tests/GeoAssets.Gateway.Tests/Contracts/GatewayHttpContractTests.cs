using System.Text;
using System.Text.RegularExpressions;
using Xunit;
using static VerifyXunit.Verifier;

namespace GeoAssets.Gateway.Tests.Contracts;

/// <summary>
/// XD01-528: the HTTP contract between the gateway and the hosts behind it, pinned per route as a snapshot of the three
/// sides of one call — what the caller sent, what each backend received (<see cref="ContractTopology"/>), and what the
/// caller got back. A hostile caller (<see cref="Hostile"/>) sends the headers the gateway must overwrite or drop. Pinned:
/// <list type="bullet">
///   <item>the destination and the forwarded path and query — <c>/api/v/neutral-operator/**</c> rewritten to <c>/api/**</c>,
///   every other route as it is; <c>X-Tenant-Domain</c> (any case) choosing a silo, an unknown one the shared host;</item>
///   <item><c>/silos/{tenantDomain}/tiles/**</c> reaching that silo's <c>/tiles/**</c> with <c>X-Forwarded-Prefix:
///   /silos/{tenantDomain}</c> overwriting the caller's, every other route dropping a caller's <c>X-Forwarded-Prefix</c>, and
///   any other <c>/silos/**</c> path the gateway's own 404;</item>
///   <item><c>X-Forwarded-For/Proto/Host</c> set by the gateway from the connection, the organization headers dropped, the
///   bearer token and every other header forwarded untouched;</item>
///   <item>the answer: the backend's status, body and <c>Vary</c> passed through, its <c>Access-Control-*</c> headers dropped
///   and the gateway's own CORS headers present for the allowed origin only (preflights answered at the gateway); and the
///   <c>502 kernel.token-rejected</c> problem of a vertical host reaching the browser as the host wrote it.</item>
/// </list>
/// Tracing headers (<c>traceparent</c>…) and <c>Date</c> are left out — trace continuity is GatewayProxyBehaviourTests'.
/// </summary>
[Trait("Category", "Contract")]
[Trait("SubCategory", "Gateway")]
public sealed partial class GatewayHttpContractTests
{
    private const string Bearer = "Bearer eyJhbGciOiJSUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiJjb250cmFjdCJ9.c2lnbmF0dXJl";

    /// <summary>What a hostile caller adds to an ordinary request: spoofed forwarding and organization headers.</summary>
    private static readonly (string Name, string Value)[] Hostile =
    [
        ("Authorization", Bearer),
        ("Origin", GatewayFactory.WebOrigin),
        ("X-Forwarded-For", "198.51.100.66"),
        ("X-Forwarded-Proto", "gopher"),
        ("X-Forwarded-Host", "evil.test"),
        ("X-Forwarded-Prefix", "/evil"),
        ("X-GeoAssets-Organization-Id", "52800000-0000-4000-8000-0000000000e1"),
        ("X-Organization-Id", "52800000-0000-4000-8000-0000000000e2"),
        ("X-Custom", "kept"),
    ];

    private static readonly HashSet<string> TracingHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "traceparent", "tracestate", "baggage", "Request-Id", "Correlation-Context",
    };

    private static readonly Dictionary<string, ContractCase> Cases = new ContractCase[]
    {
        new("kernel-features", "GET", "/api/geoassets/features?bbox=-39,-13,-38,-12&limit=10", Hostile),
        new("kernel-catch-all-api", "GET", "/api/identity/me", Hostile),
        new("kernel-wms", "GET", "/wms?SERVICE=WMS&REQUEST=GetMap&LAYERS=assets&CRS=EPSG:3857", Hostile),
        new("kernel-wfs", "GET", "/wfs?SERVICE=WFS&REQUEST=GetFeature&typeNames=assets", Hostile),
        new("kernel-tile", "GET", "/tiles/assets/cafe0001/14/6100/8700.mvt", [.. Hostile, ("Accept-Encoding", "gzip, br")]),
        new("kernel-tile-silo-header", "GET", "/tiles/assets/cafe0001/14/6100/8700.mvt", [.. Hostile, ("Accept-Encoding", "gzip"), ("X-Tenant-Domain", "COELBA.local")]),
        new("kernel-api-silo-header", "GET", "/api/geoassets/features/write-access", [.. Hostile, ("X-Tenant-Domain", ContractTopology.SiloDomain)]),
        new("kernel-api-unknown-tenant", "GET", "/api/geoassets/features/write-access", [.. Hostile, ("X-Tenant-Domain", "unknown.local")]),
        new("silo-path-style", "GET", "/silos/coelba.local/tiles/style.json", Hostile),
        new("silo-path-tile-other-case", "GET", "/silos/COELBA.LOCAL/tiles/assets/cafe0001/14/6100/8700.mvt?props=height", [.. Hostile, ("X-Tenant-Domain", "unknown.local")]),
        new("silo-path-unknown-domain", "GET", "/silos/unknown.local/tiles/style.json", Hostile),
        new("silo-path-non-tile", "GET", "/silos/coelba.local/api/geoassets/features", Hostile),
        new("neutral-operator-create", "POST", "/api/v/neutral-operator/workflow/service-orders?dryRun=true", Hostile, """{"orderTypeId":"shared-use-pole-work"}"""),
        new("neutral-operator-silo-header", "GET", "/api/v/neutral-operator/workflow/service-orders/o1", [.. Hostile, ("X-Tenant-Domain", ContractTopology.SiloDomain)]),
        new("neutral-operator-token-rejected", "GET", "/api/v/neutral-operator/workflow/service-orders/token-rejected", Hostile),
        new("ip-billing", "GET", "/api/ip-billing/municipios?page=1", Hostile),
        new("field-service", "POST", "/api/field-service/inspections", Hostile, """{"orderId":"o1"}"""),
        new("cors-preflight", "OPTIONS", "/api/v/neutral-operator/workflow/service-orders",
            [("Origin", GatewayFactory.WebOrigin), ("Access-Control-Request-Method", "POST"), ("Access-Control-Request-Headers", "authorization,content-type")]),
        new("cors-disallowed-origin", "GET", "/api/geoassets/features", [("Authorization", Bearer), ("Origin", "https://evil.test")]),
    }.ToDictionary(c => c.Name, StringComparer.Ordinal);

    public static TheoryData<string> CaseNames => [.. Cases.Keys];

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task TheRoute_ForwardsAndAnswers_AsTheVerifiedContract(string caseName)
    {
        var contractCase = Cases[caseName];
        await using var topology = await ContractTopology.StartAsync();

        using var request = new HttpRequestMessage(new HttpMethod(contractCase.Method), new Uri(contractCase.Target, UriKind.Relative));
        foreach (var (name, value) in contractCase.Headers) request.Headers.TryAddWithoutValidation(name, value);
        if (contractCase.Body is not null) request.Content = new StringContent(contractCase.Body, Encoding.UTF8, "application/json");

        using var response = await topology.Client.SendAsync(request);
        var responseBody = await response.Content.ReadAsStringAsync();

        var snapshot = new
        {
            Request = new { contractCase.Method, contractCase.Target, Headers = Sorted(contractCase.Headers.Select(h => (h.Name, h.Value))), contractCase.Body },
            Forwarded = topology.Forwarded.Select(seen => new
            {
                seen.Backend,
                seen.Method,
                seen.Path,
                seen.Query,
                Headers = Sorted(seen.Headers.Where(h => !TracingHeaders.Contains(h.Key)).Select(h => (h.Key, h.Value))),
                seen.Body,
            }).ToList(),
            Response = new
            {
                Status = (int)response.StatusCode,
                Headers = ResponseHeaders(response),
                Body = TraceIdValue().Replace(responseBody, "\"traceId\":\"{traceId}\""),
            },
        };

        await Verify(snapshot, ContractSnapshots.Settings()).UseParameters(caseName);
    }

    private static SortedDictionary<string, string> Sorted(IEnumerable<(string Name, string Value)> headers)
    {
        var sorted = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in headers) sorted[name] = value;
        return sorted;
    }

    /// <summary>Every response header as the gateway sent it — each header line its own entry, so a duplicate shows — but <c>Date</c>.</summary>
    private static SortedDictionary<string, string[]> ResponseHeaders(HttpResponseMessage response)
    {
        var headers = new SortedDictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers.NonValidated.Concat(response.Content.Headers.NonValidated))
        {
            if (string.Equals(header.Key, "Date", StringComparison.OrdinalIgnoreCase) || TracingHeaders.Contains(header.Key)) continue;
            headers[header.Key] = [.. header.Value];
        }

        return headers;
    }

    [GeneratedRegex("\"traceId\":\"[^\"]*\"", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TraceIdValue();

    private sealed record ContractCase(string Name, string Method, string Target, (string Name, string Value)[] Headers, string? Body = null);
}
