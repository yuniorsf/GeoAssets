using FluentAssertions;
using GeoAssets.Identity.Authentication;
using GeoAssets.MAUI.Services.Identity;
using GeoAssets.Shared.Interfaces;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.MAUI.Tests;

public sealed class MauiMsalUnconfiguredTests
{
    private const string Scope = "api://x/access_as_user";
    private static readonly Uri BaseUrl = new("https://gateway.test");

    private static readonly MauiMsalClient Msal = MauiMsalClient.Unconfigured("AzureAdCiamMaui:ClientId is not set.");

    private static IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["GeoAssetsServer:BaseUrl"] = BaseUrl.ToString(),
        ["GeoAssetsServer:ApiScope"] = Scope,
    }).Build();

    private static ApiScopeRoutes Routes() => new(BaseUrl, Scope);

    private sealed class StubHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Seen { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen = request;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }

    [Fact]
    public async Task GetAuthenticationState_IsUnauthenticated()
    {
        var provider = new MauiMsalAuthenticationStateProvider(Msal, Config(), Routes());

        var state = await provider.GetAuthenticationStateAsync();

        state.User.Identity!.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public Task SignInInteractive_ThrowsNotConfigured()
    {
        var provider = new MauiMsalAuthenticationStateProvider(Msal, Config(), Routes());

        return provider.Invoking(p => p.SignInInteractiveAsync(CancellationToken.None))
            .Should().ThrowAsync<MauiAuthenticationNotConfiguredException>();
    }

    [Fact]
    public async Task SignOut_RaisesUnauthenticatedStateChange()
    {
        var provider = new MauiMsalAuthenticationStateProvider(Msal, Config(), Routes());
        Task<AuthenticationState>? raised = null;
        provider.AuthenticationStateChanged += task => raised = task;

        await provider.SignOutAsync(CancellationToken.None);

        raised.Should().NotBeNull();
        (await raised!).User.Identity!.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public async Task AuthorizationHandler_SendsNoAuthorizationHeader()
    {
        var inner = new StubHandler();
        using var handler = new MsalAuthorizationHandler(Msal, Routes(), NullLogger<MsalAuthorizationHandler>.Instance)
        {
            InnerHandler = inner,
        };
        using var invoker = new HttpMessageInvoker(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(BaseUrl, "/api/geoassets/features"));

        using var response = await invoker.SendAsync(request, CancellationToken.None);

        inner.Seen.Should().BeSameAs(request);
        request.Headers.Authorization.Should().BeNull();
    }

    [Fact]
    public async Task MapTileAccess_UnderBaseUrl_IsUnavailable()
    {
        var provider = new MsalMapTileAccessProvider(Msal, Routes(), NullLogger<MsalMapTileAccessProvider>.Instance);

        var access = await provider.GetAccessAsync(new Uri(BaseUrl, "/wms?layers=a"), CancellationToken.None);

        access.Should().Be(MapTileAccess.Unavailable);
    }
}
