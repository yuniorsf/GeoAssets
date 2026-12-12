using FluentAssertions;
using GeoAssets.Identity.Authentication;
using GeoAssets.MAUI.Services.Identity;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-667: signing out ends on the app's root, which shows MAUI's sign-in page to a signed-out user — not on the Web's
/// <c>/login</c>, a route MAUI doesn't have ("Page not found").
/// </summary>
public sealed class MauiAuthNavigationServiceTests
{
    private const string Scope = "api://x/access_as_user";
    private static readonly Uri BaseUrl = new("https://gateway.test");

    private sealed class RecordingNavigationManager : NavigationManager
    {
        private readonly TaskCompletionSource<string> _navigated = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public RecordingNavigationManager() => Initialize("https://0.0.0.1/", "https://0.0.0.1/field-work");

        public Task<string> Navigated => _navigated.Task;

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            Uri = ToAbsoluteUri(uri).ToString();
            _navigated.TrySetResult(ToBaseRelativePath(Uri));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("/login")]
    public async Task SignOut_EndsOnTheAppsRoot(string? returnUrl)
    {
        var navigation = new RecordingNavigationManager();
        var service = new MauiAuthNavigationService(NewProvider(), navigation, NullLogger<MauiAuthNavigationService>.Instance);

        if (returnUrl is null)
        {
            service.NavigateToLogout();
        }
        else
        {
            service.NavigateToLogout(returnUrl);
        }

        var landedOn = await navigation.Navigated.WaitAsync(TimeSpan.FromSeconds(10));
        landedOn.Should().BeEmpty("the base-relative path of the app's root is empty");
    }

    private static MauiMsalAuthenticationStateProvider NewProvider() => new(
        MauiMsalClient.Unconfigured("AzureAdCiamMaui:ClientId is not set."),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["GeoAssetsServer:BaseUrl"] = BaseUrl.ToString(),
            ["GeoAssetsServer:ApiScope"] = Scope,
        }).Build(),
        new ApiScopeRoutes(BaseUrl, Scope));
}
