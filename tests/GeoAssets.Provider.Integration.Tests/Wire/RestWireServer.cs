using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using WireMock.Logging;
using WireMock.RequestBuilders;
using WireMock.Server;

namespace GeoAssets.Provider.Integration.Tests.Wire;

/// <summary>
/// A WireMock stand-in for a GeoAssets server's <c>/api/geoassets</c> (XD01-529): the endpoints the REST provider calls,
/// healthy by default at a low priority, and the faults a test injects on one endpoint above them. A
/// <see cref="WireFault.ConnectionReset"/> on an endpoint puts a <see cref="ResettingFront"/> before the server: call
/// <see cref="ApiBase"/> for the base URL to connect to.
/// </summary>
internal sealed class RestWireServer : IAsyncDisposable
{
    public const string ApiPath = "/api/geoassets";

    private const int HealthyPriority = 100;
    private const int FaultPriority = 1;

    private ResettingFront? _front;

    public RestWireServer()
    {
        Server.Given(Get("/features")).AtPriority(HealthyPriority).RespondWith(WireStubs.Json(new[] { Pole("p1", "Pole 1"), Pole("p2", "Pole 2") }));
        Server.Given(Get("/asset-types")).AtPriority(HealthyPriority).RespondWith(WireStubs.RawJson("[]"));
        Server.Given(Get("/layers")).AtPriority(HealthyPriority).RespondWith(WireStubs.RawJson("[]"));
        Server.Given(Get("/layer-rules")).AtPriority(HealthyPriority).RespondWith(WireStubs.RawJson("[]"));
        Server.Given(Get("/features/write-access")).AtPriority(HealthyPriority).RespondWith(WireStubs.Json(FullAccess));
        Server.Given(Get("/features/bounds")).AtPriority(HealthyPriority).RespondWith(WireStubs.Json(new[] { Pole("p1", "Pole 1") }));
    }

    public static SiloFeatureWriteAccess FullAccess { get; } = new(new FeatureWriteAccess(true, null), new FeatureWriteAccess(true, null));

    public WireMockServer Server { get; } = WireMockServer.Start();

    /// <summary>The base URL a provider connects to: the server's, or the resetting front's once a reset is injected.</summary>
    public string ApiBase => (_front?.Url ?? Server.Url) + ApiPath;

    /// <summary>The request lines the front reset.</summary>
    public IReadOnlyCollection<string> ResetRequests => _front?.ResetRequests ?? [];

    public static GeoFeature Pole(string id, string name) =>
        new() { Id = id, Geometry = new GeoPoint(-38.5, -12.97), Properties = { Name = name } };

    public static IRequestBuilder Get(string path) => Request.Create().WithPath(ApiPath + path).UsingGet();

    public static IRequestBuilder Put(string path) => Request.Create().WithPath(ApiPath + path).UsingPut();

    public static IRequestBuilder Post(string path) => Request.Create().WithPath(ApiPath + path).UsingPost();

    public static IRequestBuilder Delete(string path) => Request.Create().WithPath(ApiPath + path).UsingDelete();

    /// <summary>Answers <paramref name="request"/> healthily with <paramref name="response"/>, above the defaults.</summary>
    public void On(IRequestBuilder request, WireMock.ResponseBuilders.IResponseBuilder response) =>
        Server.Given(request).AtPriority(FaultPriority + 1).RespondWith(response);

    /// <summary>
    /// Injects <paramref name="fault"/> on the requests <paramref name="request"/> matches — or, for a connection reset,
    /// on the request lines starting with <paramref name="resetLinePrefix"/> (e.g. <c>PUT /api/geoassets/features/</c>).
    /// </summary>
    public void Inject(WireFault fault, IRequestBuilder request, string resetLinePrefix, string okBody = "[]")
    {
        if (fault == WireFault.ConnectionReset)
        {
            _front = new ResettingFront(Server.Url!, line => line.StartsWith(resetLinePrefix, StringComparison.Ordinal));
            return;
        }

        Server.Given(request).AtPriority(FaultPriority).RespondWith(WireStubs.Fault(fault, okBody));
    }

    /// <summary>The requests that reached the server (a reset one never does), with <paramref name="method"/> and a path
    /// starting with <see cref="ApiPath"/> + <paramref name="pathPrefix"/>.</summary>
    public IReadOnlyList<ILogEntry> Received(string method, string pathPrefix) =>
        [.. Server.LogEntries.Where(e =>
            string.Equals(e.Method(), method, StringComparison.OrdinalIgnoreCase)
            && e.Path().StartsWith(ApiPath + pathPrefix, StringComparison.Ordinal))];

    /// <summary>How many times <paramref name="method"/> <paramref name="pathPrefix"/> was sent: received or reset.</summary>
    public int Sent(string method, string pathPrefix) =>
        Received(method, pathPrefix).Count
        + ResetRequests.Count(line => line.StartsWith($"{method} {ApiPath}{pathPrefix}", StringComparison.Ordinal));

    public async ValueTask DisposeAsync()
    {
        if (_front is not null) await _front.DisposeAsync();
        Server.Stop();
        Server.Dispose();
    }
}
