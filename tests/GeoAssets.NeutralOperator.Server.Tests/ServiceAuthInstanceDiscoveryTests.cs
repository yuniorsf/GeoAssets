using System.Net;
using FluentAssertions;
using GeoAssets.NeutralOperator.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Identity.Client;
using Xunit;

namespace GeoAssets.NeutralOperator.Server.Tests;

/// <summary>
/// XD01-657: <c>ServiceAuth:InstanceDiscovery</c> — on by default; off, the ServiceCaller token is asked straight from the
/// authority's token endpoint, never from <c>login.microsoftonline.com</c>'s instance discovery (which refuses the E2E
/// stack's test identity provider, <c>AADSTS50049</c>).
/// </summary>
public sealed class ServiceAuthInstanceDiscoveryTests
{
    private static readonly Uri TestAuthority = new("https://idp:8443/e2e00000-0000-4000-8000-000000000531");

    [Fact]
    public void InstanceDiscovery_IsOnByDefault_AndBindsFromConfiguration()
    {
        new ServiceAuthOptions().InstanceDiscovery.Should().BeTrue();

        var bound = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal) { ["ServiceAuth:InstanceDiscovery"] = "false" })
            .Build().GetSection("ServiceAuth").Get<ServiceAuthOptions>();

        bound!.InstanceDiscovery.Should().BeFalse();
    }

    [Fact]
    public async Task DiscoveryOff_AsksTheAuthorityItself()
    {
        var http = new RecordingHttpClientFactory();

        await AcquireAsync(Options(instanceDiscovery: false), http);

        http.Requests.Should().NotBeEmpty();
        http.Requests.Should().OnlyContain(u => string.Equals(u.Authority, "idp:8443", StringComparison.Ordinal));
        http.Requests[0].AbsolutePath.Should().Be("/e2e00000-0000-4000-8000-000000000531/oauth2/v2.0/token");
    }

    [Fact]
    public async Task DiscoveryOn_AsksMicrosoftAboutTheAuthorityFirst()
    {
        var http = new RecordingHttpClientFactory();

        await AcquireAsync(Options(instanceDiscovery: true), http);

        http.Requests.Should().NotBeEmpty();
        http.Requests[0].Host.Should().Be("login.microsoftonline.com");
        http.Requests[0].AbsolutePath.Should().EndWith("/discovery/instance");
    }

    private static ServiceAuthOptions Options(bool instanceDiscovery) => new()
    {
        Enabled = true,
        ClientId = "a6000000-0000-4000-8000-000000000526",
        ClientSecret = "test-secret",
        Scope = "api://11111111-0000-4000-8000-000000000526/.default",
        InstanceDiscovery = instanceDiscovery,
    };

    private static async Task AcquireAsync(ServiceAuthOptions options, RecordingHttpClientFactory http)
    {
        var provider = new EntraCiamServiceAuthTokenProvider(options, TestAuthority, http);
        try
        {
            await provider.GetAccessTokenAsync();
        }
        catch (MsalException)
        {
            // The recording client answers 404 to everything: only the requests MSAL made are under test.
        }
    }

    /// <summary>MSAL's HTTP client: records every request and answers 404.</summary>
    private sealed class RecordingHttpClientFactory : HttpMessageHandler, IMsalHttpClientFactory
    {
        public List<Uri> Requests { get; } = [];

        public HttpClient GetHttpClient() => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
        }
    }
}
