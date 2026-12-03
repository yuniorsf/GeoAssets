using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using GeoAssets.Testing.Oidc;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace GeoAssets.Server.Tests.Oidc;

/// <summary>
/// XD01-526: the kernel's real bearer validation (<c>AddGeoAssetsAuthentication</c> → the Entra CIAM provider →
/// Microsoft.Identity.Web/JwtBearer, the <c>AzureAdCiam:AdditionalAudiences</c> widening of <see cref="KernelAudiences"/>)
/// against a local OpenID Connect provider (<see cref="OidcTestServer"/>, WireMock.Net): the host is pointed at it through
/// <c>AzureAdCiam</c> settings only — no <c>PostConfigure</c> of the JwtBearer options, no test authentication handler — so it
/// downloads the metadata and the JWKS and validates the RS256 signature, issuer, audience and lifetime itself.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Gateway")]
public sealed class KernelOidcBearerValidationTests : IDisposable
{
    private const string Route = "/whoami";
    private const string VerticalAudience = OidcAudiences.NeutralOperator;

    private readonly OidcTestServer _idp = OidcTestServer.Start();

    public void Dispose() => _idp.Dispose();

    private Task<IHost> StartKernelAsync(params string[] additionalAudiences)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(_idp.CiamSettings(OidcAudiences.Kernel, additionalAudiences)).Build();

        return new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddGeoAssetsAuthentication(configuration);
                });
                webHost.Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapGet(
                        Route,
                        (HttpContext context) => context.User.FindFirst("aud")?.Value + "|" + ObjectIdOf(context)));
                });
            })
            .StartAsync();
    }

    // JwtBearer maps the inbound claim types (MapInboundClaims), so oid arrives under its long name.
    private static string? ObjectIdOf(HttpContext context) =>
        GeoAssets.Identity.Authentication.ClaimMapping.EntraDefault.ObjectIdClaimTypes
            .Select(type => context.User.FindFirst(type)?.Value)
            .FirstOrDefault(value => value is not null);

    private static async Task<(HttpStatusCode Status, string Body)> GetAsync(IHost host, string? token)
    {
        using var client = host.GetTestClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync(new Uri(Route, UriKind.Relative));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<HttpStatusCode> StatusAsync(IHost host, string? token) => (await GetAsync(host, token)).Status;

    // ── a validly signed token ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task APersonasTokenForTheKernel_IsValidatedAgainstTheDownloadedKeys_AndAccepted()
    {
        using var host = await StartKernelAsync();

        var (status, body) = await GetAsync(host, _idp.Token(OidcPersonas.CemarOperator).Build());

        status.Should().Be(HttpStatusCode.OK);
        body.Should().Be(OidcAudiences.Kernel + "|" + OidcPersonas.CemarOperator.ObjectId);
        _idp.MetadataRequests.Should().BeGreaterThan(0, "the kernel read the provider's metadata");
        _idp.JwksRequests.Should().BeGreaterThan(0, "the kernel read the provider's signing keys");
    }

    [Fact]
    public async Task AnAppOnlyServiceCallerToken_IsAccepted()
    {
        using var host = await StartKernelAsync();

        (await StatusAsync(host, _idp.Token(OidcPersonas.ServiceCaller).Build())).Should().Be(HttpStatusCode.OK);
    }

    // ── AzureAdCiam:AdditionalAudiences (KernelAudiences) ─────────────────────────────────────────────────────────

    [Fact]
    public async Task WithoutAdditionalAudiences_AVerticalsAudience_IsRefused()
    {
        using var host = await StartKernelAsync();

        (await StatusAsync(host, _idp.Token(OidcPersonas.NeutralOperatorReviewer).Build())).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task WithTheVerticalsAudienceListed_ItsToken_IsAccepted_AndTheKernelsOwnStillIs()
    {
        using var host = await StartKernelAsync(VerticalAudience);

        (await GetAsync(host, _idp.Token(OidcPersonas.NeutralOperatorReviewer).Build())).Body.Should().StartWith(VerticalAudience + "|");
        (await StatusAsync(host, _idp.Token(OidcPersonas.KernelAdmin).Build())).Should().Be(HttpStatusCode.OK);
        (await StatusAsync(host, _idp.Token(OidcPersonas.KernelAdmin).WithAudience(OidcAudiences.AppIdAudience(OidcAudiences.Kernel)).Build()))
            .Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task WithAnotherAudienceListed_AnUnlistedAudience_IsStillRefused()
    {
        using var host = await StartKernelAsync(OidcAudiences.IpBilling);

        (await StatusAsync(host, _idp.Token(OidcPersonas.NeutralOperatorReviewer).Build())).Should().Be(HttpStatusCode.Unauthorized);
        (await StatusAsync(host, _idp.Token(OidcPersonas.KernelAdmin).WithAudience(OidcAudiences.IpBilling).Build())).Should().Be(HttpStatusCode.OK);
    }

    // ── negative tokens: only the audience set widens ─────────────────────────────────────────────────────────────

    public static TheoryData<string> Forgeries => new()
    {
        "no-token", "expired", "not-yet-valid", "foreign-key", "foreign-key-claiming-the-active-kid", "wrong-issuer",
        "wrong-tenant-issuer", "no-audience", "alg-none", "alg-confusion-hs256", "no-scope-nor-role",
    };

    private string? Forged(string kind)
    {
        var token = _idp.Token(OidcPersonas.NeutralOperatorReviewer);
        return kind switch
        {
            "no-token" => null,
            "expired" => token.Expired().Build(),
            "not-yet-valid" => token.NotYetValid().Build(),
            "foreign-key" => token.SignedByForeignKey().Build(),
            "foreign-key-claiming-the-active-kid" => token.SignedByForeignKey(claimActiveKeyId: true).Build(),
            "wrong-issuer" => token.WithIssuer("https://evil.example/" + _idp.TenantId + "/v2.0").Build(),
            "wrong-tenant-issuer" => token.WithIssuer($"{_idp.Origin}/{Guid.NewGuid()}/v2.0").Build(),
            "no-audience" => token.WithoutAudience().Build(),
            "alg-none" => token.WithoutSignature().Build(),
            "alg-confusion-hs256" => token.HmacSignedWithPublicKey().Build(),
            "no-scope-nor-role" => token.WithScopes().WithRoles().Build(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    [Theory]
    [MemberData(nameof(Forgeries))]
    public async Task WhenWidened_ANegativeToken_IsRefused(string forgery)
    {
        using var host = await StartKernelAsync(VerticalAudience);

        (await StatusAsync(host, _idp.Token(OidcPersonas.NeutralOperatorReviewer).Build())).Should().Be(HttpStatusCode.OK, "the genuine token is accepted");
        (await StatusAsync(host, Forged(forgery))).Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── key rotation: the JWKS refresh is observed ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AfterAKeyRotation_ATokenOfTheNewKey_IsAccepted_AndTheStillPublishedOldKeyToo()
    {
        using var host = await StartKernelAsync();
        var oldKey = _idp.ActiveKey;
        (await StatusAsync(host, _idp.Token(OidcPersonas.KernelAdmin).Build())).Should().Be(HttpStatusCode.OK);
        var jwksFetchesBefore = _idp.JwksRequests;

        var newKey = _idp.RotateKey();

        (await EventuallyAsync(host, _idp.Token(OidcPersonas.KernelAdmin).SignedBy(newKey).Build(), HttpStatusCode.OK))
            .Should().Be(HttpStatusCode.OK, "an unknown kid makes the kernel re-read the JWKS, which now has the new key");
        _idp.JwksRequests.Should().BeGreaterThan(jwksFetchesBefore);
        (await StatusAsync(host, _idp.Token(OidcPersonas.KernelAdmin).SignedBy(oldKey).Build())).Should().Be(HttpStatusCode.OK, "the old key is still published");
    }

    [Fact]
    public async Task ATokenOfARetiredKey_IsRefused_ByAKernelThatReadsTheKeysAfterTheRetirement()
    {
        var oldKey = _idp.ActiveKey;
        var newKey = _idp.RotateKey();
        _idp.RetireKey(oldKey.KeyId);
        using var host = await StartKernelAsync();

        (await StatusAsync(host, _idp.Token(OidcPersonas.KernelAdmin).SignedBy(newKey).Build())).Should().Be(HttpStatusCode.OK);
        (await StatusAsync(host, _idp.Token(OidcPersonas.KernelAdmin).SignedBy(oldKey).Build())).Should().Be(HttpStatusCode.Unauthorized);
        _idp.PublishedKeyIds.Should().Equal(newKey.KeyId);
    }

    /// <summary>
    /// A key retired while the kernel runs (XD01-544): JwtBearer hands IdentityModel its configuration manager, whose
    /// last-known-good configurations (<c>BaseConfigurationManager.UseLastKnownGoodConfiguration</c>, on by default) still
    /// validate a token whose key the re-read JWKS no longer has — for <c>AzureAdCiam:LastKnownGoodLifetime</c> (default 5
    /// minutes instead of IdentityModel's one hour) after that configuration was last the current one, and not after. The
    /// lifetime is timed by IdentityModel with the wall clock (no public clock seam), so the test configures 5 seconds and
    /// reads the 5-minute default off the configuration manager of a kernel started without the setting. The gateway keeps
    /// no last-known-good configuration (<c>GatewayOidcTokenValidationTests</c>).
    /// </summary>
    [Fact]
    public async Task AfterAKeyIsRetiredWhileTheKernelRuns_ItsTokens_AreHonouredFromTheLastKnownGoodConfiguration_OnlyForItsLifetime()
    {
        var lifetime = TimeSpan.FromSeconds(5);
        using var host = await BearerHosts.StartAsync(_idp, BearerHost.Kernel, lifetime);
        var oldKey = _idp.ActiveKey;
        var oldKeyToken = _idp.Token(OidcPersonas.KernelAdmin).SignedBy(oldKey).Build();
        var lastValidatedWithOldKeys = TimeProvider.System.GetUtcNow();
        (await StatusAsync(host, oldKeyToken)).Should().Be(HttpStatusCode.OK);

        var newKey = _idp.RotateKey();
        _idp.RetireKey(oldKey.KeyId);
        (await EventuallyAsync(host, _idp.Token(OidcPersonas.KernelAdmin).SignedBy(newKey).Build(), HttpStatusCode.OK))
            .Should().Be(HttpStatusCode.OK, "the kernel re-read the JWKS, which has only the new key");

        (TimeProvider.System.GetUtcNow() - lastValidatedWithOldKeys).Should().BeLessThan(lifetime, "the checks below run inside the window");
        (await StatusAsync(host, oldKeyToken))
            .Should().Be(HttpStatusCode.OK, "the configuration that had the old key is still a last-known-good one");
        (await StatusAsync(host, _idp.Token(OidcPersonas.KernelAdmin).SignedByForeignKey().Build()))
            .Should().Be(HttpStatusCode.Unauthorized, "a key no configuration ever had is refused");

        var refusedAt = await BearerHosts.FirstAsync(host, oldKeyToken, HttpStatusCode.Unauthorized, lifetime + TimeSpan.FromSeconds(10));
        refusedAt.Should().NotBeNull("once the last-known-good lifetime ran out, the retired key is refused");
        (refusedAt!.Value - lastValidatedWithOldKeys).Should().BeGreaterThanOrEqualTo(lifetime, "not before the lifetime ran out");

        using var defaultKernel = await BearerHosts.StartAsync(_idp, BearerHost.Kernel);
        defaultKernel.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(JwtBearerDefaults.AuthenticationScheme)
            .ConfigurationManager.Should().BeAssignableTo<BaseConfigurationManager>()
            .Which.LastKnownGoodLifetime.Should().Be(TimeSpan.FromMinutes(5), "without the setting the window is 5 minutes, not IdentityModel's hour");
    }

    /// <summary>
    /// Sends <paramref name="token"/> until it gets <paramref name="expected"/> (at most 10 s): a validator may answer the
    /// first request of an unknown kid from its cached keys and re-read the JWKS in the background.
    /// </summary>
    private static async Task<HttpStatusCode> EventuallyAsync(IHost host, string token, HttpStatusCode expected)
    {
        var deadline = TimeProvider.System.GetUtcNow() + TimeSpan.FromSeconds(10);
        HttpStatusCode status;
        do
        {
            status = await StatusAsync(host, token);
            if (status == expected) return status;
            await Task.Delay(TimeSpan.FromMilliseconds(100), TimeProvider.System);
        }
        while (TimeProvider.System.GetUtcNow() < deadline);

        return status;
    }
}
