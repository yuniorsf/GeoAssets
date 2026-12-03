using System.Collections.Concurrent;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>
/// Access tokens from the stack's identity provider (oidc-server-mock behind its TLS front, deploy/test/idp): a persona's by
/// the password grant of the <c>geoassets-e2e</c> client, the service caller's by client credentials. The IdP's certificate
/// is checked against the stack's own CA (<c>E2E_IDP_CA_CERT</c>), never accepted blindly. Tokens are cached per
/// (user, scope) for the run — they live an hour.
/// </summary>
internal sealed class TokenClient : IDisposable
{
    private readonly E2ESettings _settings;
    private readonly HttpClient _http;
    private readonly X509Certificate2? _ca;
    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _cache = new(StringComparer.Ordinal);

    public TokenClient(E2ESettings settings)
    {
        _settings = settings;
        _ca = settings.CaCertificatePath is { Length: > 0 } path && File.Exists(path)
            ? X509CertificateLoader.LoadCertificateFromFile(path)
            : null;

        // The stack's CA is the only root the IdP's certificate may chain to (no custom callback, no blanket trust).
        var handler = new SocketsHttpHandler();
        if (_ca is not null)
        {
            var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
            policy.CustomTrustStore.Add(_ca);
            handler.SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = policy };
        }

        _http = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>A user's token for <paramref name="apiClientId"/>'s <c>access_as_user</c> scope.</summary>
    public Task<string> UserTokenAsync(string username, string apiClientId, CancellationToken ct) =>
        _cache.GetOrAdd(
            $"user|{username}|{apiClientId}",
            _ => new Lazy<Task<string>>(() => RequestAsync(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["grant_type"] = "password",
                    ["client_id"] = _settings.ClientId,
                    ["client_secret"] = _settings.ClientSecret,
                    ["username"] = username,
                    ["password"] = _settings.Password,
                    ["scope"] = $"api://{apiClientId}/access_as_user",
                },
                ct))).Value;

    /// <summary>The <c>GeoAssets.ServiceCaller</c> app's token for the kernel API (what a vertical host sends to a ledger).</summary>
    public Task<string> ServiceCallerTokenAsync(string kernelClientId, CancellationToken ct) =>
        _cache.GetOrAdd(
            $"app|{kernelClientId}",
            _ => new Lazy<Task<string>>(() => RequestAsync(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = _settings.ServiceCallerClientId,
                    ["client_secret"] = _settings.ServiceCallerSecret,
                    ["scope"] = $"api://{kernelClientId}/.default",
                },
                ct))).Value;

    public void Dispose()
    {
        _http.Dispose();
        _ca?.Dispose();
    }

    private async Task<string> RequestAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(form);
        using var response = await _http.PostAsync(_settings.TokenEndpoint, content, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"The IdP refused the token request ({(int)response.StatusCode}): {body}");

        return JsonNode.Parse(body)?["access_token"]?.GetValue<string>()
            ?? throw new InvalidOperationException($"The IdP answered no access_token: {body}");
    }
}
