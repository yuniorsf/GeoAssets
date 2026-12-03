using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>The stack's one API origin (<c>E2E_GATEWAY_URL</c>): every call of the suite goes through it, as a client's would.</summary>
internal sealed class Gateway(Uri baseAddress) : IDisposable
{
    private readonly HttpClient _http = new() { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(60) };

    public Task<GatewayResponse> GetAsync(string path, string? token, CancellationToken ct, IReadOnlyDictionary<string, string>? headers = null) =>
        SendAsync(HttpMethod.Get, path, token, body: null, ct, headers);

    public Task<GatewayResponse> PostAsync(string path, string? token, object? body, CancellationToken ct, IReadOnlyDictionary<string, string>? headers = null) =>
        SendAsync(HttpMethod.Post, path, token, body, ct, headers);

    public Task<GatewayResponse> PutAsync(string path, string? token, object? body, CancellationToken ct, IReadOnlyDictionary<string, string>? headers = null) =>
        SendAsync(HttpMethod.Put, path, token, body, ct, headers);

    public async Task<GatewayResponse> SendAsync(
        HttpMethod method, string path, string? token, object? body, CancellationToken ct, IReadOnlyDictionary<string, string>? headers = null)
    {
        var uri = new Uri(path.TrimStart('/'), UriKind.Relative);
        using var request = new HttpRequestMessage(method, uri);
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        foreach (var (name, value) in headers ?? new Dictionary<string, string>(StringComparer.Ordinal))
            request.Headers.TryAddWithoutValidation(name, value);
        if (body is not null)
        {
            var json = body is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(body, JsonDefaults.Web);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using var response = await _http.SendAsync(request, ct);
        return new GatewayResponse(method.Method, new Uri(_http.BaseAddress!, uri), response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    public void Dispose() => _http.Dispose();
}
