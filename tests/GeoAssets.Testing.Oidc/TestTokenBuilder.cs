using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace GeoAssets.Testing.Oidc;

/// <summary>
/// A fluent builder of an Entra-shaped v2.0 access token issued by an <see cref="OidcTestServer"/> (XD01-526). By default:
/// that server's issuer and <c>tid</c>, <c>ver</c> 2.0, the <see cref="OidcAudiences.Kernel"/> audience, valid from a minute
/// ago for an hour on <see cref="TimeProvider.System"/>, RS256-signed with the server's active key. The negative variants
/// (<see cref="Expired"/>, <see cref="NotYetValid"/>, <see cref="SignedByForeignKey"/>, <see cref="WithoutSignature"/>,
/// <see cref="HmacSignedWithPublicKey"/>, a wrong <see cref="WithIssuer"/>/<see cref="WithAudience"/>) build tokens a correct
/// validator must refuse.
/// </summary>
public sealed class TestTokenBuilder
{
    private readonly OidcTestServer _server;
    private readonly Dictionary<string, object> _claims = new(StringComparer.Ordinal);
    private TimeProvider _clock = TimeProvider.System;
    private string _issuer;
    private TimeSpan _notBefore = TimeSpan.FromMinutes(-1);
    private TimeSpan? _expires = TimeSpan.FromHours(1);
    private Signing _signing = Signing.Active;
    private OidcSigningKey? _key;
    private string? _keyIdOverride;

    internal TestTokenBuilder(OidcTestServer server)
    {
        _server = server;
        _issuer = server.Issuer;
        _claims[OidcClaimTypes.TenantId] = server.TenantId;
        _claims[OidcClaimTypes.Version] = "2.0";
        _claims[OidcClaimTypes.Audience] = OidcAudiences.Kernel;
        _claims[OidcClaimTypes.AuthorizedParty] = OidcAudiences.WebClient;
    }

    private enum Signing
    {
        Active,
        Key,
        None,
        HmacWithPublicKey,
    }

    /// <summary>The persona's identity, roles, scopes, organization and audience (replacing any set before).</summary>
    public TestTokenBuilder ForPersona(OidcPersona persona)
    {
        ArgumentNullException.ThrowIfNull(persona);

        WithObjectId(persona.ObjectId).WithSubject(persona.Subject).WithAudience(persona.Audience).WithRoles([.. persona.Roles]);
        if (persona.IsApplication)
        {
            _claims.Remove(OidcClaimTypes.Scope);
            _claims.Remove(OidcClaimTypes.Name);
            _claims.Remove(OidcClaimTypes.PreferredUsername);
            _claims[OidcClaimTypes.IdentityType] = "app";
        }
        else
        {
            WithScopes([.. persona.Scopes]);
            _claims[OidcClaimTypes.Name] = persona.DisplayName;
            _claims[OidcClaimTypes.PreferredUsername] = persona.Email;
            _claims.Remove(OidcClaimTypes.IdentityType);
        }

        if (persona.OrganizationId is { } organization) WithOrganization(organization);
        else _claims.Remove(OidcClaimTypes.OrganizationId);
        return this;
    }

    public TestTokenBuilder WithObjectId(string objectId) => WithClaim(OidcClaimTypes.ObjectId, objectId);

    public TestTokenBuilder WithSubject(string subject) => WithClaim(OidcClaimTypes.Subject, subject);

    /// <summary>The organization claim (<paramref name="claimType"/>, default <see cref="OidcClaimTypes.OrganizationId"/>).</summary>
    public TestTokenBuilder WithOrganization(Guid organizationId, string claimType = OidcClaimTypes.OrganizationId) =>
        WithClaim(claimType, organizationId.ToString());

    /// <summary>The <c>roles</c> claim (an array, even of one); none removes it.</summary>
    public TestTokenBuilder WithRoles(params string[] roles) => ArrayClaim(OidcClaimTypes.Roles, roles);

    /// <summary>The <c>scp</c> claim (space-separated, as Entra writes it); none removes it.</summary>
    public TestTokenBuilder WithScopes(params string[] scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        if (scopes.Length == 0) _claims.Remove(OidcClaimTypes.Scope);
        else _claims[OidcClaimTypes.Scope] = string.Join(' ', scopes);
        return this;
    }

    /// <summary>The <c>aud</c> claim: one audience as a string, several as an array.</summary>
    public TestTokenBuilder WithAudience(params string[] audiences)
    {
        ArgumentNullException.ThrowIfNull(audiences);
        if (audiences.Length == 0) _claims.Remove(OidcClaimTypes.Audience);
        else _claims[OidcClaimTypes.Audience] = audiences.Length == 1 ? audiences[0] : audiences;
        return this;
    }

    /// <summary>No <c>aud</c> claim at all.</summary>
    public TestTokenBuilder WithoutAudience() => WithAudience();

    public TestTokenBuilder WithIssuer(string issuer)
    {
        _issuer = issuer;
        return this;
    }

    /// <summary>Any claim (a string, number, bool or array); replaces one of the same type.</summary>
    public TestTokenBuilder WithClaim(string type, object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _claims[type] = value;
        return this;
    }

    public TestTokenBuilder WithoutClaim(string type)
    {
        _claims.Remove(type);
        return this;
    }

    /// <summary>The clock the lifetime is computed from.</summary>
    public TestTokenBuilder At(TimeProvider clock)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        return this;
    }

    /// <summary><c>nbf</c> and <c>exp</c> relative to the clock's now (<c>null</c> <paramref name="expires"/> = no <c>exp</c>).</summary>
    public TestTokenBuilder WithLifetime(TimeSpan notBefore, TimeSpan? expires)
    {
        _notBefore = notBefore;
        _expires = expires;
        return this;
    }

    /// <summary>Expired two hours ago (well beyond any validator's clock skew).</summary>
    public TestTokenBuilder Expired() => WithLifetime(TimeSpan.FromHours(-3), TimeSpan.FromHours(-2));

    /// <summary>Valid only from two hours from now.</summary>
    public TestTokenBuilder NotYetValid() => WithLifetime(TimeSpan.FromHours(2), TimeSpan.FromHours(3));

    /// <summary>Signed with <paramref name="key"/> (e.g. a retired key) instead of the server's active key.</summary>
    public TestTokenBuilder SignedBy(OidcSigningKey key)
    {
        _key = key ?? throw new ArgumentNullException(nameof(key));
        _signing = Signing.Key;
        return this;
    }

    /// <summary>
    /// Signed with the server's unpublished <see cref="OidcTestServer.ForeignKey"/>: a forged signature. With
    /// <paramref name="claimActiveKeyId"/> the header names the active key's <c>kid</c>, so the validator finds a key and the
    /// signature itself must fail.
    /// </summary>
    public TestTokenBuilder SignedByForeignKey(bool claimActiveKeyId = false)
    {
        SignedBy(_server.ForeignKey);
        _keyIdOverride = claimActiveKeyId ? _server.ActiveKey.KeyId : null;
        return this;
    }

    /// <summary>An unsigned token (<c>alg</c> <c>none</c>, empty signature).</summary>
    public TestTokenBuilder WithoutSignature()
    {
        _signing = Signing.None;
        return this;
    }

    /// <summary>
    /// The <c>alg</c>-confusion attack: HS256 with the active key's public PEM as the HMAC secret and its <c>kid</c> — a
    /// validator that let the token's <c>alg</c> pick the algorithm for an RSA key would accept it.
    /// </summary>
    public TestTokenBuilder HmacSignedWithPublicKey()
    {
        _signing = Signing.HmacWithPublicKey;
        return this;
    }

    /// <summary>The compact JWT.</summary>
    public string Build()
    {
        var now = _clock.GetUtcNow();
        var claims = new Dictionary<string, object>(_claims, StringComparer.Ordinal);
        var handler = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false };
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _issuer,
            Claims = claims,
            IssuedAt = (now + _notBefore).UtcDateTime,
            NotBefore = (now + _notBefore).UtcDateTime,
            Expires = _expires is { } expires ? (now + expires).UtcDateTime : null,
            SigningCredentials = SigningCredentials(),
        };

        return handler.CreateToken(descriptor);
    }

    private SigningCredentials? SigningCredentials()
    {
        switch (_signing)
        {
            case Signing.None:
                return null;
            case Signing.HmacWithPublicKey:
                var active = _server.ActiveKey;
                var secret = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(active.PublicKeyPem())) { KeyId = active.KeyId };
                return new SigningCredentials(secret, SecurityAlgorithms.HmacSha256);
            case Signing.Key when _key is not null:
                if (_keyIdOverride is null) return _key.SigningCredentials();
                var renamed = new RsaSecurityKey(_key.SecurityKey.Rsa) { KeyId = _keyIdOverride };
                return new SigningCredentials(renamed, SecurityAlgorithms.RsaSha256);
            default:
                return _server.ActiveKey.SigningCredentials();
        }
    }

    private TestTokenBuilder ArrayClaim(string type, string[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length == 0) _claims.Remove(type);
        else _claims[type] = values;
        return this;
    }
}
