using System.Text;
using FluentAssertions;
using GeoAssets.Identity.Authentication;
using GeoAssets.MAUI.Services.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Identity.Client;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-580: the "GeoAssetsServer" client's <see cref="MsalAuthorizationHandler"/> sends the signed-in user's token only
/// to the gateway's origin (<c>GeoAssetsServer:BaseUrl</c>); a REST or WFS entry on any other origin — another scheme or
/// port of the same host included — gets no <c>Authorization</c> header. MSAL.NET answers from a seeded token cache, and
/// any network call it would make fails the test.
/// </summary>
public sealed class MsalAuthorizationHandlerOriginTests
{
    private const string ClientId = "11111111-2222-3333-4444-555555555555";
    private const string TenantId = "00000000-0000-0000-0000-000000000001";
    private const string Environment = "contoso.ciamlogin.com";
    private const string KernelScope = "api://kernel/access_as_user";
    private const string NeutralOperatorScope = "api://neutral-operator/access_as_user";
    private const string KernelToken = "kernel-access-token";
    private const string NeutralOperatorToken = "neutral-operator-access-token";

    private static readonly Uri BaseUrl = new("https://gateway.test/");

    private static ApiScopeRoutes Routes() =>
        new(BaseUrl, KernelScope, [new ApiScopeRoute("/api/v/neutral-operator/", NeutralOperatorScope)]);

    [Theory]
    [InlineData("https://gateway.test/api/geoassets/features", KernelToken)]
    [InlineData("https://gateway.test/wfs?service=WFS", KernelToken)]
    [InlineData("https://GATEWAY.test:443/api/geoassets/features", KernelToken)]
    [InlineData("https://gateway.test/api/v/neutral-operator/workflow/service-orders", NeutralOperatorToken)]
    public async Task GatewayOrigin_CarriesTheRoutesScopeToken(string url, string expectedToken)
    {
        using var harness = Harness.Create();

        var seen = await harness.SendAsync(new Uri(url));

        seen.Headers.Authorization.Should().NotBeNull();
        seen.Headers.Authorization!.Scheme.Should().Be("Bearer");
        seen.Headers.Authorization.Parameter.Should().Be(expectedToken);
    }

    [Fact]
    public async Task RelativeUri_IsResolvedAgainstTheGateway()
    {
        using var harness = Harness.Create();

        var seen = await harness.SendAsync(new Uri("api/geoassets/features", UriKind.Relative));

        seen.Headers.Authorization!.Parameter.Should().Be(KernelToken);
    }

    [Theory]
    [InlineData("https://thirdparty.example/api/geoassets/features")]
    [InlineData("https://thirdparty.example/geoserver/wfs?service=WFS")]
    [InlineData("http://gateway.test/api/geoassets/features")]
    [InlineData("https://gateway.test:8443/api/geoassets/features")]
    [InlineData("https://gateway.test.thirdparty.example/api/geoassets/features")]
    [InlineData("https://thirdparty.example/api/v/neutral-operator/workflow/service-orders")]
    public async Task ForeignOrigin_GetsNoAuthorizationHeader_AndMsalIsNotAsked(string url)
    {
        using var harness = Harness.Create();

        var seen = await harness.SendAsync(new Uri(url));

        seen.Headers.Authorization.Should().BeNull();
        harness.Cache.Reads.Should().Be(0);
    }

    [Fact]
    public async Task ProtocolRelativeUri_IsForeign()
    {
        using var harness = Harness.Create();

        var seen = await harness.SendAsync(new Uri("//thirdparty.example/wfs", UriKind.Relative));

        seen.Headers.Authorization.Should().BeNull();
        harness.Cache.Reads.Should().Be(0);
    }

    private sealed class Harness : IDisposable
    {
        private readonly MsalAuthorizationHandler _handler;
        private readonly RecordingHandler _inner;

        private Harness(MsalAuthorizationHandler handler, RecordingHandler inner, SeededTokenCache cache)
        {
            _handler = handler;
            _inner = inner;
            Cache = cache;
        }

        public SeededTokenCache Cache { get; }

        public static Harness Create()
        {
            var settings = MauiMsalSettings.Read(
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["AzureAdCiamMaui:ClientId"] = ClientId,
                    ["AzureAdCiamMaui:Authority"] = $"https://{Environment}/{TenantId}",
                }).Build(),
                "com.geoassets.app");
            var msal = MauiMsalClient.Create(settings, configurePlatform: builder => builder
                .WithInstanceDiscovery(false)
                .WithHttpClientFactory(new NoNetworkHttpClientFactory()));
            msal.Application.Should().NotBeNull();

            var cache = new SeededTokenCache();
            msal.Application!.UserTokenCache.SetBeforeAccess(cache.BeforeAccess);

            var inner = new RecordingHandler();
            var handler = new MsalAuthorizationHandler(msal, Routes(), NullLogger<MsalAuthorizationHandler>.Instance)
            {
                InnerHandler = inner,
            };
            return new Harness(handler, inner, cache);
        }

        public async Task<HttpRequestMessage> SendAsync(Uri uri)
        {
            using var invoker = new HttpMessageInvoker(_handler, disposeHandler: false);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await invoker.SendAsync(request, CancellationToken.None);
            return _inner.Seen ?? throw new InvalidOperationException("The request was not sent on.");
        }

        public void Dispose() => _handler.Dispose();
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Seen { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen = request;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }

    private sealed class NoNetworkHttpClientFactory : IMsalHttpClientFactory
    {
        public HttpClient GetHttpClient() => new(new NoNetworkHandler());

        private sealed class NoNetworkHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                throw new InvalidOperationException($"MSAL tried the network: {request.RequestUri}");
        }
    }

    /// <summary>
    /// One signed-in account with an access token per scope, valid for the next hour, in MSAL's V3 cache format (MSAL
    /// ignores a token expiring implausibly far ahead), plus the refresh token MSAL lists an account by — never redeemed,
    /// since the access tokens are fresh.
    /// </summary>
    private sealed class SeededTokenCache
    {
        private const string HomeAccountId = "user-object-id." + TenantId;

        private readonly byte[] _serialized;

        public SeededTokenCache()
        {
            var now = TimeProvider.System.GetUtcNow();
            var cachedAt = now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            var expiresOn = now.AddHours(1).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            _serialized = Encoding.UTF8.GetBytes($$"""
                {
                  "Account": {
                    "{{HomeAccountId}}-{{Environment}}-{{TenantId}}": {
                      "home_account_id": "{{HomeAccountId}}",
                      "environment": "{{Environment}}",
                      "realm": "{{TenantId}}",
                      "local_account_id": "user-object-id",
                      "username": "user@contoso.test",
                      "authority_type": "MSSTS"
                    }
                  },
                  "AccessToken": {
                    {{AccessToken(KernelScope, KernelToken, cachedAt, expiresOn)}},
                    {{AccessToken(NeutralOperatorScope, NeutralOperatorToken, cachedAt, expiresOn)}}
                  },
                  "IdToken": {},
                  "RefreshToken": {
                    "{{HomeAccountId}}-{{Environment}}-refreshtoken-{{ClientId}}--": {
                      "home_account_id": "{{HomeAccountId}}",
                      "environment": "{{Environment}}",
                      "client_id": "{{ClientId}}",
                      "credential_type": "RefreshToken",
                      "secret": "refresh-token-never-redeemed"
                    }
                  },
                  "AppMetadata": {}
                }
                """);
        }

        public int Reads { get; private set; }

        public void BeforeAccess(TokenCacheNotificationArgs args)
        {
            Reads++;
            args.TokenCache.DeserializeMsalV3(_serialized);
        }

        private static string AccessToken(string scope, string secret, string cachedAt, string expiresOn) => $$"""
            "{{HomeAccountId}}-{{Environment}}-accesstoken-{{ClientId}}-{{TenantId}}-{{scope}}": {
              "home_account_id": "{{HomeAccountId}}",
              "environment": "{{Environment}}",
              "client_id": "{{ClientId}}",
              "credential_type": "AccessToken",
              "realm": "{{TenantId}}",
              "target": "{{scope}}",
              "secret": "{{secret}}",
              "cached_at": "{{cachedAt}}",
              "expires_on": "{{expiresOn}}",
              "extended_expires_on": "{{expiresOn}}"
            }
            """;
    }
}
