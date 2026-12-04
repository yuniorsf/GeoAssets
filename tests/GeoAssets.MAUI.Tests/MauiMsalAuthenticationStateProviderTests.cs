using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using GeoAssets.Identity.Authentication;
using GeoAssets.MAUI.Services.Identity;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensibility;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-581: the signed-in user's state is authenticated — MSAL's own <see cref="AuthenticationResult.ClaimsPrincipal"/>
/// has an identity without an authentication type, which Blazor's <c>AuthorizeRouteView</c> treats as anonymous. MSAL.NET
/// runs for real: the silent path from a seeded token cache, the interactive path through a custom web UI and a token
/// endpoint answered in process. Nothing reaches the network.
/// </summary>
public sealed class MauiMsalAuthenticationStateProviderTests
{
    private const string ClientId = "11111111-2222-3333-4444-555555555555";
    private const string TenantId = "00000000-0000-0000-0000-000000000001";
    private const string Environment = "contoso.ciamlogin.com";
    private const string ObjectId = "user-object-id";
    private const string HomeAccountId = ObjectId + "." + TenantId;
    private const string ApiScope = "api://kernel/access_as_user";
    private const string UserName = "user@contoso.test";
    private const string DisplayName = "Contoso User";

    private static readonly Uri BaseUrl = new("https://gateway.test/");

    [Fact]
    public async Task GetAuthenticationState_WithACachedAccount_IsAuthenticated_WithTheIdTokensClaims()
    {
        var harness = Harness.Create(TokenEndpoint.Unreachable, SeededCache.SignedIn());

        var state = await harness.Provider.GetAuthenticationStateAsync();

        AssertSignedIn(state);
    }

    [Fact]
    public async Task GetAuthenticationState_WithoutAnAccount_IsAnonymous()
    {
        var harness = Harness.Create(TokenEndpoint.Unreachable, SeededCache.Empty());

        var state = await harness.Provider.GetAuthenticationStateAsync();

        state.User.Identity!.IsAuthenticated.Should().BeFalse();
        state.User.Claims.Should().BeEmpty();
    }

    [Fact]
    public async Task GetAuthenticationState_WhenTheRefreshTokenIsRejected_IsAnonymous()
    {
        var harness = Harness.Create(TokenEndpoint.InvalidGrant, SeededCache.AccountWithoutAccessToken());

        var state = await harness.Provider.GetAuthenticationStateAsync();

        state.User.Identity!.IsAuthenticated.Should().BeFalse();
        harness.Endpoint.Requests.Should().Be(1);
    }

    [Fact]
    public async Task SignInInteractive_NotifiesAnAuthenticatedState_WithTheIdTokensClaims()
    {
        var harness = Harness.Create(TokenEndpoint.IssuesTokens, SeededCache.Empty());
        Task<AuthenticationState>? notified = null;
        harness.Provider.AuthenticationStateChanged += task => notified = task;

        await harness.Provider.SignInInteractiveAsync(CancellationToken.None);

        notified.Should().NotBeNull();
        AssertSignedIn(await notified!);
        harness.Endpoint.Requests.Should().Be(1);
    }

    [Fact]
    public async Task SignInInteractive_ThenGetAuthenticationState_StaysAuthenticated()
    {
        var harness = Harness.Create(TokenEndpoint.IssuesTokens, SeededCache.Empty());

        await harness.Provider.SignInInteractiveAsync(CancellationToken.None);
        var state = await harness.Provider.GetAuthenticationStateAsync();

        AssertSignedIn(state);
        harness.Endpoint.Requests.Should().Be(1);
    }

    [Fact]
    public async Task SignedInState_IsMappedToTheCurrentUser()
    {
        var harness = Harness.Create(TokenEndpoint.Unreachable, SeededCache.SignedIn());

        var user = ClaimMapping.EntraDefault.Map((await harness.Provider.GetAuthenticationStateAsync()).User);

        user.Should().NotBeNull();
    }

    private static void AssertSignedIn(AuthenticationState state)
    {
        state.User.Identity!.IsAuthenticated.Should().BeTrue();
        state.User.Identity.AuthenticationType.Should().Be(MauiMsalAuthenticationStateProvider.AuthenticationType);
        state.User.FindFirst("oid")!.Value.Should().Be(ObjectId);
        state.User.FindFirst("preferred_username")!.Value.Should().Be(UserName);
        state.User.FindFirst("name")!.Value.Should().Be(DisplayName);
        state.User.FindFirst("tid")!.Value.Should().Be(TenantId);
    }

    /// <summary>An unsigned id token (MSAL reads its claims without validating it) for the test user.</summary>
    private static string IdToken()
    {
        var now = TimeProvider.System.GetUtcNow();
        return string.Join('.',
            Base64Url("""{"alg":"none","typ":"JWT"}"""),
            Base64Url($$"""
                {
                  "aud": "{{ClientId}}",
                  "iss": "https://{{Environment}}/{{TenantId}}/v2.0",
                  "iat": {{now.ToUnixTimeSeconds()}},
                  "nbf": {{now.ToUnixTimeSeconds()}},
                  "exp": {{now.AddHours(1).ToUnixTimeSeconds()}},
                  "oid": "{{ObjectId}}",
                  "sub": "subject-{{ObjectId}}",
                  "tid": "{{TenantId}}",
                  "name": "{{DisplayName}}",
                  "preferred_username": "{{UserName}}",
                  "ver": "2.0"
                }
                """),
            string.Empty);
    }

    private static string ClientInfo() => Base64Url($$"""{"uid":"{{ObjectId}}","utid":"{{TenantId}}"}""");

    private static string Base64Url(string json) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string UnixSeconds(DateTimeOffset value) => value.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    private sealed class Harness
    {
        private Harness(MauiMsalAuthenticationStateProvider provider, TokenEndpoint endpoint)
        {
            Provider = provider;
            Endpoint = endpoint;
        }

        public MauiMsalAuthenticationStateProvider Provider { get; }

        public TokenEndpoint Endpoint { get; }

        public static Harness Create(TokenEndpoint endpoint, SeededCache cache)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["AzureAdCiamMaui:ClientId"] = ClientId,
                ["AzureAdCiamMaui:Authority"] = $"https://{Environment}/{TenantId}",
                ["GeoAssetsServer:ApiScope"] = ApiScope,
            }).Build();
            var msal = MauiMsalClient.Create(MauiMsalSettings.Read(configuration, "com.geoassets.app"), configurePlatform: builder => builder
                .WithInstanceDiscovery(false)
                .WithHttpClientFactory(endpoint));
            msal.Application.Should().NotBeNull();
            cache.Attach(msal.Application!.UserTokenCache);

            var provider = new MauiMsalAuthenticationStateProvider(
                msal, configuration, new ApiScopeRoutes(BaseUrl, ApiScope), request => request.WithCustomWebUi(new AuthorizingWebUi()));
            return new Harness(provider, endpoint);
        }
    }

    /// <summary>Answers MSAL's authorization request as the identity provider would after the user signs in.</summary>
    private sealed class AuthorizingWebUi : ICustomWebUi
    {
        public Task<Uri> AcquireAuthorizationCodeAsync(Uri authorizationUri, Uri redirectUri, CancellationToken cancellationToken)
        {
            var state = authorizationUri.Query.TrimStart('?').Split('&')
                .Select(pair => pair.Split('=', 2))
                .Single(pair => string.Equals(pair[0], "state", StringComparison.Ordinal))[1];
            return Task.FromResult(new Uri($"{redirectUri}?code=authorization-code&state={state}"));
        }
    }

    /// <summary>MSAL's HTTP client: the token endpoint answered in process, anything else fails the test.</summary>
    private sealed class TokenEndpoint : HttpMessageHandler, IMsalHttpClientFactory
    {
        private readonly Func<HttpResponseMessage>? _answer;

        private TokenEndpoint(Func<HttpResponseMessage>? answer) => _answer = answer;

        public static TokenEndpoint Unreachable => new(null);

        public static TokenEndpoint InvalidGrant => new(() => Json(HttpStatusCode.BadRequest, """
            {"error":"invalid_grant","error_description":"AADSTS70000: The refresh token has expired.","error_codes":[70000]}
            """));

        public static TokenEndpoint IssuesTokens => new(() => Json(HttpStatusCode.OK, $$"""
            {
              "token_type": "Bearer",
              "scope": "{{ApiScope}} openid profile offline_access",
              "expires_in": 3600,
              "ext_expires_in": 3600,
              "access_token": "kernel-access-token",
              "refresh_token": "refresh-token",
              "id_token": "{{IdToken()}}",
              "client_info": "{{ClientInfo()}}"
            }
            """));

        public int Requests { get; private set; }

        public HttpClient GetHttpClient() => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isTokenEndpoint = request.Method == HttpMethod.Post
                && request.RequestUri?.AbsolutePath.EndsWith("/oauth2/v2.0/token", StringComparison.Ordinal) == true;
            if (_answer is null || !isTokenEndpoint)
                throw new InvalidOperationException($"MSAL tried the network: {request.Method} {request.RequestUri}");

            Requests++;
            return Task.FromResult(_answer());
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    /// <summary>MSAL's token cache in its V3 format, kept in memory across the test's reads and writes.</summary>
    private sealed class SeededCache
    {
        private byte[]? _serialized;

        private SeededCache(byte[]? serialized) => _serialized = serialized;

        public static SeededCache Empty() => new(null);

        public static SeededCache SignedIn() => new(Serialize(withAccessToken: true));

        public static SeededCache AccountWithoutAccessToken() => new(Serialize(withAccessToken: false));

        public void Attach(ITokenCache cache)
        {
            cache.SetBeforeAccess(args =>
            {
                if (_serialized is not null)
                    args.TokenCache.DeserializeMsalV3(_serialized);
            });
            cache.SetAfterAccess(args =>
            {
                if (args.HasStateChanged)
                    _serialized = args.TokenCache.SerializeMsalV3();
            });
        }

        private static byte[] Serialize(bool withAccessToken)
        {
            var now = TimeProvider.System.GetUtcNow();
            var accessTokens = withAccessToken
                ? $$"""
                    "{{HomeAccountId}}-{{Environment}}-accesstoken-{{ClientId}}-{{TenantId}}-{{ApiScope}}": {
                      "home_account_id": "{{HomeAccountId}}",
                      "environment": "{{Environment}}",
                      "client_id": "{{ClientId}}",
                      "credential_type": "AccessToken",
                      "realm": "{{TenantId}}",
                      "target": "{{ApiScope}}",
                      "secret": "kernel-access-token",
                      "cached_at": "{{UnixSeconds(now)}}",
                      "expires_on": "{{UnixSeconds(now.AddHours(1))}}",
                      "extended_expires_on": "{{UnixSeconds(now.AddHours(1))}}"
                    }
                    """
                : string.Empty;
            return Encoding.UTF8.GetBytes($$"""
                {
                  "Account": {
                    "{{HomeAccountId}}-{{Environment}}-{{TenantId}}": {
                      "home_account_id": "{{HomeAccountId}}",
                      "environment": "{{Environment}}",
                      "realm": "{{TenantId}}",
                      "local_account_id": "{{ObjectId}}",
                      "username": "{{UserName}}",
                      "authority_type": "MSSTS"
                    }
                  },
                  "AccessToken": { {{accessTokens}} },
                  "IdToken": {
                    "{{HomeAccountId}}-{{Environment}}-idtoken-{{ClientId}}-{{TenantId}}-": {
                      "home_account_id": "{{HomeAccountId}}",
                      "environment": "{{Environment}}",
                      "realm": "{{TenantId}}",
                      "client_id": "{{ClientId}}",
                      "credential_type": "IdToken",
                      "secret": "{{IdToken()}}"
                    }
                  },
                  "RefreshToken": {
                    "{{HomeAccountId}}-{{Environment}}-refreshtoken-{{ClientId}}--": {
                      "home_account_id": "{{HomeAccountId}}",
                      "environment": "{{Environment}}",
                      "client_id": "{{ClientId}}",
                      "credential_type": "RefreshToken",
                      "secret": "refresh-token"
                    }
                  },
                  "AppMetadata": {}
                }
                """);
        }
    }
}
