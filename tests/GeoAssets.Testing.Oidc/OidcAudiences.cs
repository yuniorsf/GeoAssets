namespace GeoAssets.Testing.Oidc;

/// <summary>
/// The API registrations of the test tenant (XD01-526) — each host's <c>AzureAdCiam:ClientId</c> in a test, and the
/// <c>aud</c> of a token for it (CIAM model (b): one registration per API, XD01-390).
/// </summary>
public static class OidcAudiences
{
    public const string Kernel = "11111111-0000-4000-8000-000000000526";
    public const string NeutralOperator = "22222222-0000-4000-8000-000000000526";
    public const string IpBilling = "33333333-0000-4000-8000-000000000526";
    public const string FieldService = "44444444-0000-4000-8000-000000000526";

    /// <summary>The Web SPA's client id — the <c>azp</c> of a delegated token.</summary>
    public const string WebClient = "55555555-0000-4000-8000-000000000526";

    /// <summary>The MAUI app's public native client (XD01-656), redirect <c>msauth.com.geoassets.app://auth</c>.</summary>
    public const string MauiClient = "66666666-0000-4000-8000-000000000656";

    /// <summary><c>api://{clientId}</c>, the App ID URI form of an audience (v1.0 tokens).</summary>
    public static string AppIdAudience(string clientId) => "api://" + clientId;
}
