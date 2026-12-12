using GeoAssets.Shared.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace GeoAssets.MAUI.Services.Identity;

/// <summary>
/// <see cref="IAuthNavigationService"/> for GeoAssets.MAUI (XD01-52). Unlike
/// <c>BlazorRemoteAuthNavigationService</c> (Web), which navigates to a URL that a separate
/// remote-auth handler intercepts, a native app has no such URL — "navigating to login/logout"
/// here means invoking MSAL directly through <see cref="MauiMsalAuthenticationStateProvider"/>.
///
/// Fire-and-forget with logging on failure, matching this codebase's existing idiom for
/// synchronous event-handler-shaped methods wrapping async work (see
/// <c>ProviderConnectionMapRenderer.OnEntryAdded</c>). The MAUI login page itself calls
/// <see cref="MauiMsalAuthenticationStateProvider.SignInInteractiveAsync"/> directly instead of
/// going through <see cref="NavigateToLogin"/>, so it can await the result and show a specific
/// error message — this implementation exists for the shared <see cref="IAuthNavigationService"/>
/// contract (e.g. TopBar's sign-out button), where no such UI feedback is expected.
/// </summary>
internal sealed partial class MauiAuthNavigationService(
    MauiMsalAuthenticationStateProvider authStateProvider,
    NavigationManager navigationManager,
    ILogger<MauiAuthNavigationService> logger) : IAuthNavigationService
{
    /// <summary>Where a sign-out ends: the app's root, which shows the sign-in page to a signed-out user.</summary>
    internal const string SignedOutRoute = "/";

    public void NavigateToLogin(string returnUrl = "/") => _ = SignInAndNavigateAsync(returnUrl);

    /// <summary>
    /// Signs out and goes to the app's root (XD01-667): MAUI shows its sign-in page (<c>MauiLogin</c>) on any route a
    /// signed-out user may not see, and has no <c>/login</c> route — the <paramref name="returnUrl"/> the shared callers
    /// pass is the Web's post-sign-out page, which here showed "Page not found".
    /// </summary>
    public void NavigateToLogout(string returnUrl = "/login") => _ = SignOutAndNavigateAsync(SignedOutRoute);

    private async Task SignInAndNavigateAsync(string returnUrl)
    {
        try
        {
            await authStateProvider.SignInInteractiveAsync();
            navigationManager.NavigateTo(returnUrl);
        }
        catch (Exception ex)
        {
            LogSignInFailed(logger, ex);
        }
    }

    private async Task SignOutAndNavigateAsync(string returnUrl)
    {
        try
        {
            await authStateProvider.SignOutAsync();
            navigationManager.NavigateTo(returnUrl);
        }
        catch (Exception ex)
        {
            LogSignOutFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Interactive MSAL sign-in failed")]
    private static partial void LogSignInFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "MSAL sign-out failed")]
    private static partial void LogSignOutFailed(ILogger logger, Exception ex);
}
