using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using GeoAssets.Identity.Authorization.Services;

namespace GeoAssets.FieldService.Server.Tests.CallerOrganization;

/// <summary>
/// The kernel as the FieldService host sees it, in process (XD01-579): the primary handler of every outgoing
/// <see cref="HttpClient"/> of the host, answering the caller-scoped identity routes the chassis' kernel identity reads —
/// <c>GET /api/identity/me</c> and <c>GET /api/identity/me/cross-org-entitlements</c> — for the callers issued here, by the
/// bearer token forwarded to it, and recording every request it receives. Any other route answers 404. Thread-safe.
/// </summary>
internal sealed class KernelIdentityStub : HttpMessageHandler
{
    public const string MePath = "/api/identity/me";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<string, KernelCaller> _callers = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<(string Path, string? Authorization)> _requests = new();

    /// <summary>Makes every identity answer 503 while true.</summary>
    public bool Unavailable { get; set; }

    /// <summary>A new bearer token for <paramref name="caller"/>.</summary>
    public string Issue(KernelCaller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var token = $"token-{Guid.NewGuid():N}";
        _callers[token] = caller;
        return token;
    }

    public bool TryGetCaller(string token, out KernelCaller caller) => _callers.TryGetValue(token, out caller!);

    /// <summary>How many requests the kernel received with <paramref name="token"/> as their bearer token.</summary>
    public int RequestsWith(string token) =>
        _requests.Count(r => string.Equals(r.Authorization, $"Bearer {token}", StringComparison.Ordinal));

    /// <summary>How many <c>/api/identity/me</c> requests the kernel received, whatever their token.</summary>
    public int IdentityCalls => _requests.Count(r => string.Equals(r.Path, MePath, StringComparison.Ordinal));

    /// <summary>How many <c>/api/identity/me</c> requests the kernel received with <paramref name="token"/>.</summary>
    public int IdentityCallsWith(string token) =>
        _requests.Count(r => string.Equals(r.Path, MePath, StringComparison.Ordinal)
            && string.Equals(r.Authorization, $"Bearer {token}", StringComparison.Ordinal));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var path = request.RequestUri!.AbsolutePath;
        var authorization = request.Headers.Authorization?.ToString();
        _requests.Enqueue((path, authorization));

        var token = request.Headers.Authorization is { Scheme: "Bearer", Parameter: { } parameter } ? parameter : null;
        var isMe = string.Equals(path, MePath, StringComparison.Ordinal);
        var isEntitlements = string.Equals(path, MePath + "/cross-org-entitlements", StringComparison.Ordinal);
        if (request.Method != HttpMethod.Get || (!isMe && !isEntitlements))
            return Task.FromResult(Problem(HttpStatusCode.NotFound, "kernel.stub-not-found", $"The stubbed kernel has no route {request.Method} {path}."));
        if (Unavailable)
            return Task.FromResult(Problem(HttpStatusCode.ServiceUnavailable, "kernel.unavailable", "The kernel is down."));
        if (token is null || !_callers.TryGetValue(token, out var caller))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        if (caller.KernelRefusesAsMismatched)
            return Task.FromResult(Problem(HttpStatusCode.Forbidden, "organization.mismatch", "The token names an organization other than the one the user is a member of."));

        var body = isMe
            ? JsonSerializer.Serialize(
                new
                {
                    id = caller.UserId,
                    email = $"{token}@example.test",
                    displayName = token,
                    organizationId = caller.RecordedOrganization,
                    roles = Array.Empty<string>(),
                    claims = Array.Empty<object>(),
                    // XD01-655: the ledger writes these tests make require serviceorders:approve; every stubbed caller holds it.
                    permissions = new[] { "serviceorders:approve" },
                },
                Web)
            : JsonSerializer.Serialize(CrossOrgEntitlementsDto.None, Web);
        return Task.FromResult(Json(HttpStatusCode.OK, body));
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Problem(HttpStatusCode status, string code, string detail) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { status = (int)status, code, detail }, Web), Encoding.UTF8, "application/problem+json"),
        };
}
