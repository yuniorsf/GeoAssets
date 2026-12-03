using System.Globalization;
using System.Net;
using System.Text.Json;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace GeoAssets.Testing.Oidc;

/// <summary>
/// A local Entra-CIAM-shaped OpenID Connect identity provider for tests (XD01-526): an in-process WireMock.Net server on a
/// loopback port publishing <c>{tenant}/v2.0/.well-known/openid-configuration</c> and its JWKS
/// (<c>{tenant}/discovery/v2.0/keys</c>) of ephemeral RSA keys, and minting RS256 tokens with <see cref="Token"/>.
/// <para>
/// A host is pointed at it through configuration only (<see cref="CiamSettings"/>): <c>AzureAdCiam:Instance</c> = this origin,
/// <c>TenantId</c>, <c>ClientId</c>, and two JwtBearer options the hosts bind from that section — <c>RequireHttpsMetadata</c>
/// <c>false</c> (the origin is plain http) and <c>TokenValidationParameters:ValidIssuer</c> = <see cref="Issuer"/>, because
/// Microsoft.Identity.Web's AAD issuer validator otherwise re-reads the metadata itself over https only; with a valid issuer
/// configured it matches the token's <c>iss</c> (and its <c>tid</c>) against it instead. Production keeps both defaults. The
/// host's own validation then downloads these keys and checks the signature, issuer, audience and lifetime for real.
/// </para>
/// <para>
/// Key rotation: <see cref="RotateKey"/> publishes a new key and signs with it from then on, keeping the previous ones
/// published until <see cref="RetireKey"/> removes one; the JWKS document always reflects the current set, so a validator
/// sees a rotation on its next metadata refresh. <see cref="ForeignKey"/> is never published (forged signatures).
/// </para>
/// </summary>
public sealed class OidcTestServer : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly WireMockServer _server;
    private readonly Lock _gate = new();
    private readonly List<OidcSigningKey> _created = [];
    private List<OidcSigningKey> _published;
    private OidcSigningKey _active;
    private int _metadataRequests;
    private int _jwksRequests;
    private volatile bool _available = true;

    private OidcTestServer(string tenantId)
    {
        TenantId = tenantId;
        _active = NewKey();
        _published = [_active];
        ForeignKey = NewKey();

        _server = WireMockServer.Start();
        Origin = _server.Url!.TrimEnd('/');

        _server
            .Given(Request.Create().WithPath(MetadataPath).UsingGet())
            .RespondWith(Response.Create().WithCallback(_ => Answer(ref _metadataRequests, MetadataJson)));
        _server
            .Given(Request.Create().WithPath(JwksPath).UsingGet())
            .RespondWith(Response.Create().WithCallback(_ => Answer(ref _jwksRequests, JwksJson)));
    }

    /// <summary>Starts a provider for <paramref name="tenantId"/> (default: a new GUID).</summary>
    public static OidcTestServer Start(string? tenantId = null) =>
        new(string.IsNullOrWhiteSpace(tenantId) ? Guid.NewGuid().ToString() : tenantId);

    /// <summary>The server's origin, e.g. <c>http://localhost:51234</c> (no trailing slash).</summary>
    public string Origin { get; }

    public string TenantId { get; }

    /// <summary>The CIAM instance a host is configured with (<c>AzureAdCiam:Instance</c>): the origin with a trailing slash.</summary>
    public string Instance => Origin + "/";

    /// <summary><c>{origin}/{tenant}/v2.0</c> — the authority, and the issuer of every token and of the metadata.</summary>
    public string Authority => $"{Origin}/{TenantId}/v2.0";

    public string Issuer => Authority;

    public string MetadataAddress => Authority + "/.well-known/openid-configuration";

    public string JwksUri => Origin + JwksPath;

    /// <summary>The key new tokens are signed with.</summary>
    public OidcSigningKey ActiveKey
    {
        get
        {
            lock (_gate) return _active;
        }
    }

    /// <summary>The <c>kid</c>s the JWKS publishes now.</summary>
    public IReadOnlyList<string> PublishedKeyIds
    {
        get
        {
            lock (_gate) return [.. _published.Select(k => k.KeyId)];
        }
    }

    /// <summary>A key the JWKS never publishes: a token signed with it is a forgery.</summary>
    public OidcSigningKey ForeignKey { get; }

    /// <summary>How many times the metadata document was fetched.</summary>
    public int MetadataRequests => Volatile.Read(ref _metadataRequests);

    /// <summary>How many times the JWKS was fetched.</summary>
    public int JwksRequests => Volatile.Read(ref _jwksRequests);

    /// <summary>While <c>false</c>, the metadata and the JWKS answer 503 (an unreachable tenant); the fetches are still counted.</summary>
    public bool Available
    {
        get => _available;
        set => _available = value;
    }

    private string MetadataPath => $"/{TenantId}/v2.0/.well-known/openid-configuration";

    private string JwksPath => $"/{TenantId}/discovery/v2.0/keys";

    /// <summary>A builder of a token issued by this provider, signed with <see cref="ActiveKey"/>, for <paramref name="persona"/> when given.</summary>
    public TestTokenBuilder Token(OidcPersona? persona = null)
    {
        var builder = new TestTokenBuilder(this);
        return persona is null ? builder : builder.ForPersona(persona);
    }

    /// <summary>Publishes a new key and makes it the signing key; the previous keys stay published until retired.</summary>
    public OidcSigningKey RotateKey()
    {
        var key = NewKey();
        lock (_gate)
        {
            _published = [.. _published, key];
            _active = key;
            return key;
        }
    }

    /// <summary>Removes <paramref name="keyId"/> from the JWKS. The signing key cannot be retired — rotate first.</summary>
    public void RetireKey(string keyId)
    {
        lock (_gate)
        {
            if (string.Equals(_active.KeyId, keyId, StringComparison.Ordinal))
                throw new InvalidOperationException($"The key '{keyId}' signs new tokens; rotate before retiring it.");

            _published = [.. _published.Where(k => !string.Equals(k.KeyId, keyId, StringComparison.Ordinal))];
        }
    }

    /// <summary>
    /// The <c>{section}:*</c> settings that point a host's CIAM bearer validation (and the gateway's token validation) at this
    /// provider: <c>Instance</c>, <c>TenantId</c>, <c>ClientId</c> = <paramref name="clientId"/> (omitted when <c>null</c>),
    /// <c>RequireHttpsMetadata</c> <c>false</c> and <c>TokenValidationParameters:ValidIssuer</c> (bound by JwtBearer from the
    /// section; see the class remarks), and each of <paramref name="additionalAudiences"/> as <c>AdditionalAudiences:{i}</c>.
    /// The gateway reads only <c>Instance</c>/<c>TenantId</c>.
    /// </summary>
    public IReadOnlyDictionary<string, string?> CiamSettings(
        string? clientId, IEnumerable<string>? additionalAudiences = null, string section = "AzureAdCiam")
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [$"{section}:Instance"] = Instance,
            [$"{section}:TenantId"] = TenantId,
            [$"{section}:RequireHttpsMetadata"] = "false",
            [$"{section}:TokenValidationParameters:ValidIssuer"] = Issuer,
        };
        if (clientId is not null) settings[$"{section}:ClientId"] = clientId;

        var index = 0;
        foreach (var audience in additionalAudiences ?? [])
            settings[string.Create(CultureInfo.InvariantCulture, $"{section}:AdditionalAudiences:{index++}")] = audience;

        return settings;
    }

    public void Dispose()
    {
        _server.Stop();
        _server.Dispose();
        lock (_gate)
        {
            _active.Dispose();
            foreach (var key in _created) key.Dispose();
            _created.Clear();
        }
    }

    private OidcSigningKey NewKey()
    {
        var key = OidcSigningKey.Create();
        lock (_gate) _created.Add(key);
        return key;
    }

    private WireMock.ResponseMessage Answer(ref int counter, Func<string> body)
    {
        Interlocked.Increment(ref counter);
        if (!_available)
        {
            return new WireMock.ResponseMessage { StatusCode = (int)HttpStatusCode.ServiceUnavailable };
        }

        return new WireMock.ResponseMessage
        {
            StatusCode = (int)HttpStatusCode.OK,
            Headers = new Dictionary<string, WireMock.Types.WireMockList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["Content-Type"] = new("application/json"),
            },
            BodyData = new WireMock.Util.BodyData
            {
                BodyAsString = body(),
                DetectedBodyType = WireMock.Types.BodyType.String,
            },
        };
    }

    private string MetadataJson() =>
        JsonSerializer.Serialize(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["issuer"] = Issuer,
            ["jwks_uri"] = JwksUri,
            ["authorization_endpoint"] = $"{Origin}/{TenantId}/oauth2/v2.0/authorize",
            ["token_endpoint"] = $"{Origin}/{TenantId}/oauth2/v2.0/token",
            ["response_types_supported"] = new[] { "code", "id_token", "code id_token", "id_token token" },
            ["subject_types_supported"] = new[] { "pairwise" },
            ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
            ["scopes_supported"] = new[] { "openid", "profile", "email", "offline_access" },
        }, Json);

    private string JwksJson()
    {
        List<OidcSigningKey> published;
        lock (_gate) published = _published;
        return JsonSerializer.Serialize(new { keys = published.Select(k => k.PublicJwk()).ToArray() }, Json);
    }
}
