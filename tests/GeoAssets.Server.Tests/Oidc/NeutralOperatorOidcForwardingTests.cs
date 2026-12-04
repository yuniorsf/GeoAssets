using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using GeoAssets.Identity.Authentication;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using GeoAssets.Server.Tests.IpBillingBridge;
using GeoAssets.Server.Tests.TokenAudiences;
using GeoAssets.Testing.Oidc;
using GeoAssets.Testing.Postgres;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Xunit;
using NeutralOperatorEntryPoint = GeoAssets.NeutralOperator.Server.ServiceOrderDbContextDesignTimeFactory;

namespace GeoAssets.Server.Tests.Oidc;

/// <summary>
/// XD01-526: the real <c>GeoAssets.NeutralOperator.Server</c> host (over a migrated database of its own on the shared PostGIS
/// server) and the kernel's identity endpoints (<see cref="StubKernel"/>) both validating RS256 tokens of one local OpenID
/// Connect provider (<see cref="OidcTestServer"/>) with their real Microsoft.Identity.Web bearer validation, pointed at it by
/// <c>AzureAdCiam</c> settings only. The host validates the caller's token for its own audience and forwards that same token
/// (<c>ForwardedBearerTokenHandler</c>) to the kernel's <c>/api/identity/me</c>; the kernel accepts it only when it lists the
/// host's audience in <c>AzureAdCiam:AdditionalAudiences</c>, and the chassis' <c>UseKernelFailureTranslation</c> turns its
/// refusal into <c>502 kernel.token-rejected</c>. Only the kernel's authorization answer is a stand-in (the token's <c>perm</c>
/// claims); every token is checked for real.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Gateway")]
public sealed class NeutralOperatorOidcForwardingTests : IDisposable
{
    private const string KernelBaseUrl = "http://kernel.test";
    private static readonly Uri OrderList = new("/api/workflow/service-orders", UriKind.Relative);
    private static readonly string[] ReadPermission = ["serviceorders:read"];

    private readonly OidcTestServer _idp = OidcTestServer.Start();

    public void Dispose() => _idp.Dispose();

    private string ReviewerToken(Func<TestTokenBuilder, TestTokenBuilder>? shape = null)
    {
        var builder = _idp.Token(OidcPersonas.NeutralOperatorReviewer).WithClaim(BridgeTokenAuthenticationHandler.PermissionClaim, ReadPermission);
        return (shape?.Invoke(builder) ?? builder).Build();
    }

    [Fact]
    public async Task WhenTheKernelListsTheHostsAudience_TheForwardedToken_IsValidatedByBoth_AndTheRequestIsServed()
    {
        await using var run = await Run.StartAsync(_idp, OidcAudiences.NeutralOperator);
        var token = ReviewerToken();

        using var client = run.ClientFor(token);
        using var response = await client.GetAsync(OrderList);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, "the body was: {0}", body);
        run.Kernel.To(HttpMethod.Get, "/api/identity/me").Should().NotBeEmpty()
            .And.OnlyContain(r => r.Token == token, "the caller's own token is what the kernel validated");
    }

    [Fact]
    public async Task WhenTheKernelDoesNotListTheHostsAudience_TheHostAnswers502TokenRejected()
    {
        await using var run = await Run.StartAsync(_idp);

        using var client = run.ClientFor(ReviewerToken());
        using var response = await client.GetAsync(OrderList);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadGateway, "the body was: {0}", body);
        body.Should().Contain("\"code\":\"kernel.token-rejected\"").And.Contain("AzureAdCiam:AdditionalAudiences");
        body.Should().Contain("The audience", "the kernel's own invalid_token description is relayed");
        run.Kernel.To(HttpMethod.Get, "/api/identity/me").Should().NotBeEmpty();
    }

    public static TheoryData<string> RefusedByTheHost => new()
    {
        "kernel-audience", "expired", "foreign-key", "foreign-key-claiming-the-active-kid", "wrong-issuer", "alg-none",
    };

    [Theory]
    [MemberData(nameof(RefusedByTheHost))]
    public async Task ATokenTheHostRefuses_Gets401_AndNeverReachesTheKernel(string kind)
    {
        await using var run = await Run.StartAsync(_idp, OidcAudiences.NeutralOperator);
        var token = ReviewerToken(builder => kind switch
        {
            "kernel-audience" => builder.WithAudience(OidcAudiences.Kernel),
            "expired" => builder.Expired(),
            "foreign-key" => builder.SignedByForeignKey(),
            "foreign-key-claiming-the-active-kid" => builder.SignedByForeignKey(claimActiveKeyId: true),
            "wrong-issuer" => builder.WithIssuer("https://evil.example/" + _idp.TenantId + "/v2.0"),
            "alg-none" => builder.WithoutSignature(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        });

        using var client = run.ClientFor(token);
        using var response = await client.GetAsync(OrderList);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        run.Kernel.To(HttpMethod.Get, "/api/identity/me").Should().BeEmpty();
    }

    /// <summary>The kernel (real bearer validation against the provider) and the real NeutralOperator host whose HTTP clients reach it.</summary>
    private sealed class Run : IAsyncDisposable
    {
        private readonly WebApplicationFactory<NeutralOperatorEntryPoint> _factory;
        private readonly HttpMessageHandler _kernelHandler;
        private readonly TrackedDatabases _databases;

        private Run(StubKernel kernel, HttpMessageHandler kernelHandler, WebApplicationFactory<NeutralOperatorEntryPoint> factory, TrackedDatabases databases)
        {
            Kernel = kernel;
            _kernelHandler = kernelHandler;
            _factory = factory;
            _databases = databases;
        }

        public StubKernel Kernel { get; }

        public static async Task<Run> StartAsync(OidcTestServer idp, params string[] kernelAdditionalAudiences)
        {
            var databases = new TrackedDatabases();
            var connectionString = await NeutralOperatorDatabase.CreateMigratedAsync(databases);
            var kernel = new StubKernel();
            await kernel.StartAsync(new KernelJwtAuthentication(kernelAdditionalAudiences, idp));
            var kernelHandler = kernel.CreateHandler();
            var serviceTokens = new SwitchableServiceAuthTokenProvider { Token = idp.Token(OidcPersonas.ServiceCaller).Build() };

            var factory = new WebApplicationFactory<NeutralOperatorEntryPoint>().WithWebHostBuilder(host =>
            {
                host.UseEnvironment("Testing");
                host.UseSetting("ConnectionStrings:NeutralOperator", connectionString);
                host.UseSetting("GeoCoreServer:BaseUrl", KernelBaseUrl);
                host.UseSetting("Observability:Otlp:Endpoint", string.Empty);
                foreach (var (key, value) in idp.CiamSettings(OidcAudiences.NeutralOperator)) host.UseSetting(key, value);

                host.ConfigureTestServices(services =>
                {
                    services.ConfigureAll<HttpClientFactoryOptions>(o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = kernelHandler));
                    services.AddSingleton<IServiceAuthTokenProvider>(serviceTokens);
                });
            });

            _ = factory.Services; // starts the host
            return new Run(kernel, kernelHandler, factory, databases);
        }

        public HttpClient ClientFor(string token)
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        public async ValueTask DisposeAsync()
        {
            await _factory.DisposeAsync();
            await Kernel.DisposeAsync();
            _kernelHandler.Dispose();
            await _databases.DisposeAsync();
        }
    }
}
