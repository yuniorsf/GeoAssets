using System.Security.Claims;
using GeoAssets.Identity.Authentication;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Identity.Client;

namespace GeoAssets.MAUI.Services.Identity;

/// <summary>
/// <see cref="AuthenticationStateProvider"/> for GeoAssets.MAUI (XD01-52), backed by MSAL.NET's
/// <see cref="IPublicClientApplication"/> (through <see cref="MauiMsalClient"/>) instead of Blazor WebAssembly's browser-redirect flow —
/// there's no URL to redirect to in a native app, so sign-in/out are direct method calls
/// (<see cref="SignInInteractiveAsync"/>/<see cref="SignOutAsync"/>) rather than navigation.
/// <see cref="MauiAuthNavigationService"/> exposes those as the shared <c>IAuthNavigationService</c>
/// contract; <see cref="MauiCurrentUserAccessor"/> reads the resulting state via
/// <see cref="GetAuthenticationStateAsync"/>, same as Blazor WASM's
/// <c>BlazorWasmCurrentUserAccessor</c> does against its own <see cref="AuthenticationStateProvider"/>.
///
/// <see cref="AuthenticationResult.ClaimsPrincipal"/> already builds a <see cref="ClaimsPrincipal"/>
/// from the ID token's claims, so no manual JWT parsing is needed here. Its identity has no authentication type, though,
/// so it is not authenticated and <c>AuthorizeRouteView</c> would show the sign-in page again: the state carries the same
/// claims in an identity of <see cref="AuthenticationType"/> instead (XD01-581).
///
/// Without valid <c>AzureAdCiamMaui</c> settings (XD01-573) the user is signed out and
/// <see cref="SignInInteractiveAsync"/> throws <see cref="MauiAuthenticationNotConfiguredException"/>.
/// </summary>
/// <param name="msal">The app's MSAL public client.</param>
/// <param name="configuration">Reads <c>GeoAssetsServer:ApiScope</c>.</param>
/// <param name="routes">The route scopes consented at sign-in.</param>
/// <param name="configureInteractive">Adjusts the interactive request before it runs; <see langword="null"/> in the app.</param>
internal sealed class MauiMsalAuthenticationStateProvider(
    MauiMsalClient msal,
    IConfiguration configuration,
    ApiScopeRoutes routes,
    Func<AcquireTokenInteractiveParameterBuilder, AcquireTokenInteractiveParameterBuilder>? configureInteractive = null)
    : AuthenticationStateProvider
{
    /// <summary>The authentication type of the signed-in user's identity (XD01-581).</summary>
    public const string AuthenticationType = "MSAL";

    private static readonly AuthenticationState Anonymous = new(new ClaimsPrincipal(new ClaimsIdentity()));

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        if (msal.Application is not { } app) return Anonymous;

        var account = (await app.GetAccountsAsync()).FirstOrDefault();
        if (account is null) return Anonymous;

        try
        {
            var result = await app.AcquireTokenSilent(RequestedScopes, account).ExecuteAsync();
            return Authenticated(result);
        }
        catch (MsalUiRequiredException)
        {
            // Cached account's tokens are expired/revoked and can't be silently refreshed —
            // treat as signed out rather than throwing; the user must sign in interactively again.
            return Anonymous;
        }
    }

    /// <summary>
    /// Launches MSAL's interactive (system-browser) sign-in flow — asking consent for the
    /// <c>GeoAssetsServer:RouteScopes</c> scopes too (XD01-397): another resource's API each, whose token
    /// <see cref="MsalAuthorizationHandler"/> acquires silently on its own, since one token request carries only one
    /// resource's scopes.
    /// </summary>
    public async Task SignInInteractiveAsync(CancellationToken ct = default)
    {
        var request = msal.GetRequiredApplication().AcquireTokenInteractive(RequestedScopes);
        if (routes.AdditionalScopes.Count > 0)
            request = request.WithExtraScopesToConsent(routes.AdditionalScopes);
        if (configureInteractive is not null)
            request = configureInteractive(request);
        var result = await request.ExecuteAsync(ct);
        NotifyAuthenticationStateChanged(Task.FromResult(Authenticated(result)));
    }

    /// <summary>Removes all cached MSAL accounts and notifies subscribers of the anonymous state.</summary>
    public async Task SignOutAsync(CancellationToken ct = default)
    {
        if (msal.Application is { } app)
        {
            foreach (var account in await app.GetAccountsAsync())
                await app.RemoveAsync(account);
        }

        NotifyAuthenticationStateChanged(Task.FromResult(Anonymous));
    }

    private static AuthenticationState Authenticated(AuthenticationResult result) =>
        new(new ClaimsPrincipal(new ClaimsIdentity(result.ClaimsPrincipal?.Claims ?? [], AuthenticationType)));

    // "openid"/"profile"/"offline_access" are valid for any Entra app registration with zero
    // extra consent, so silent/interactive acquisition always has something to request even
    // before GeoAssetsServer:ApiScope is configured with a real value.
    private IEnumerable<string> RequestedScopes
    {
        get
        {
            List<string> scopes = ["openid", "profile", "offline_access"];
            var apiScope = configuration["GeoAssetsServer:ApiScope"];
            if (!string.IsNullOrWhiteSpace(apiScope))
                scopes.Add(apiScope);
            return scopes;
        }
    }
}
