using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace GeoAssets.Testing.Oidc;

/// <summary>
/// An ephemeral RSA signing key of the test identity provider (XD01-526): generated in the test process, never persisted,
/// identified by its <see cref="KeyId"/> (<c>kid</c>).
/// </summary>
public sealed class OidcSigningKey : IDisposable
{
    private readonly RSA _rsa;

    private OidcSigningKey(RSA rsa, string keyId)
    {
        _rsa = rsa;
        KeyId = keyId;
        SecurityKey = new RsaSecurityKey(rsa) { KeyId = keyId };
    }

    /// <summary>The key's <c>kid</c>, as the JWKS publishes it and a token's header names it.</summary>
    public string KeyId { get; }

    /// <summary>The private key, for signing.</summary>
    public RsaSecurityKey SecurityKey { get; }

    /// <summary>A new 2048-bit key; <paramref name="keyId"/> defaults to a random one.</summary>
    public static OidcSigningKey Create(string? keyId = null) =>
        new(RSA.Create(2048), string.IsNullOrWhiteSpace(keyId) ? "kid-" + Guid.NewGuid().ToString("N") : keyId);

    /// <summary>RS256 credentials of this key.</summary>
    public SigningCredentials SigningCredentials() => new(SecurityKey, SecurityAlgorithms.RsaSha256);

    /// <summary>The public half as a JWK (<c>kty</c> RSA, <c>use</c> sig, <c>alg</c> RS256).</summary>
    public IReadOnlyDictionary<string, string> PublicJwk()
    {
        var parameters = _rsa.ExportParameters(includePrivateParameters: false);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["kty"] = "RSA",
            ["use"] = "sig",
            ["alg"] = SecurityAlgorithms.RsaSha256,
            ["kid"] = KeyId,
            ["n"] = Base64UrlEncoder.Encode(parameters.Modulus),
            ["e"] = Base64UrlEncoder.Encode(parameters.Exponent),
        };
    }

    /// <summary>The public key in PEM (SubjectPublicKeyInfo) — what an <c>alg</c>-confusion attacker knows.</summary>
    public string PublicKeyPem() => _rsa.ExportSubjectPublicKeyInfoPem();

    public void Dispose() => _rsa.Dispose();
}
