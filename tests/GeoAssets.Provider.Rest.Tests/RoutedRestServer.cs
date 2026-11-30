using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Providers;
using GeoAssets.Core.Services;

namespace GeoAssets.Provider.Rest.Tests;

/// <summary>
/// A fake GeoAssets REST API answering per route (XD01-494): <c>"{METHOD} {path}"</c>, the path relative to
/// <see cref="Gateway"/> as sent (escaped). The collections read at connect answer <c>[]</c> unless routed; anything else
/// unrouted answers 404 (so a silo's <c>features/write-access</c> is <see cref="SiloFeatureWriteAccess.None"/> by default).
/// Every request is recorded with its body.
/// </summary>
internal sealed class RoutedRestServer
{
    public const string Gateway = "http://localhost:8090/api/geoassets";
    public const string Silo = "coelba.local";
    private const string Root = "/api/geoassets/";

    private static readonly HashSet<string> ConnectCollections =
        new(StringComparer.Ordinal) { "GET features", "GET asset-types", "GET layers", "GET layer-rules" };

    private readonly ConcurrentDictionary<string, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _routes =
        new(StringComparer.Ordinal);

    public RoutedRestServer() =>
        Handler = new FakeHttpMessageHandler(async (request, ct) =>
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            var key = Key(request);
            Sent.Enqueue(new SentRequest(key, body, TenantHeader(request)));
            if (_routes.TryGetValue(key, out var respond)) return await respond(request, ct);
            return ConnectCollections.Contains(key) ? Json(Array.Empty<object>()) : new HttpResponseMessage(HttpStatusCode.NotFound);
        });

    public FakeHttpMessageHandler Handler { get; }

    /// <summary>Every request, in arrival order.</summary>
    public ConcurrentQueue<SentRequest> Sent { get; } = new();

    /// <summary>The routes (<c>"{METHOD} {path}"</c>) requested, in arrival order.</summary>
    public IReadOnlyList<string> Keys => [.. Sent.Select(r => r.Key)];

    public RoutedRestServer On(string key, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        _routes[key] = respond;
        return this;
    }

    public RoutedRestServer On(string key, Func<HttpResponseMessage> respond) =>
        On(key, (_, _) => Task.FromResult(respond()));

    public RoutedRestServer On(string key, HttpStatusCode status, string? body = null) =>
        On(key, () => Respond(status, body));

    public RoutedRestServer OnJson<T>(string key, T body) => On(key, () => Json(body));

    /// <summary>The silo's <c>write-access</c> answer.</summary>
    public RoutedRestServer WithWriteAccess(SiloFeatureWriteAccess access) => OnJson("GET features/write-access", access);

    public RoutedRestServer WithFullWriteAccess() =>
        WithWriteAccess(new SiloFeatureWriteAccess(new FeatureWriteAccess(true, null), new FeatureWriteAccess(true, null)));

    /// <summary>Connects an entry: a silo's (<see cref="Silo"/>) or, with a null domain, the kernel's.</summary>
    public async Task<RestAssetProvider> ConnectAsync(string? tenantDomain = Silo) =>
        (RestAssetProvider)await new RestProviderFactory(new FakeHttpClientFactory(Handler)).CreateAsync(Gateway, tenantDomain);

    public static HttpResponseMessage Json<T>(T body) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(body, options: GeoJsonSerializer.Options) };

    public static HttpResponseMessage Respond(HttpStatusCode status, string? body = null) =>
        new(status) { Content = new StringContent(body ?? string.Empty, System.Text.Encoding.UTF8, "application/json") };

    private static string Key(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        return $"{request.Method.Method} {(path.StartsWith(Root, StringComparison.Ordinal) ? path[Root.Length..] : path)}";
    }

    private static string? TenantHeader(HttpRequestMessage request) =>
        request.Headers.TryGetValues(TenantDomain.Header, out var values) ? string.Join(",", values) : null;
}
