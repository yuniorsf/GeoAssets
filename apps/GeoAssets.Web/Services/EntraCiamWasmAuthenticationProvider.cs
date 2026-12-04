using GeoAssets.Identity.Authentication;
using GeoAssets.Web.Extensions;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GeoAssets.Web.Services;

/// <summary>
/// Default <see cref="IGeoAuthenticationProvider"/> (XD01-48) for the Blazor WebAssembly
/// client: MSAL against the GeoAssets Entra External ID (CIAM) tenant, reading the
/// <c>"AzureAdCiam"</c> section in wwwroot/appsettings.json — the same behavior
/// <c>Program.cs</c> configured directly before this ticket. Internal: the composition root
/// depends on <see cref="IGeoAuthenticationProvider"/>, not this concrete type — swapping CIAM
/// vendors means passing a different implementation to
/// <see cref="GeoAssets.Web.Extensions.GeoAssetsWasmAuthenticationExtensions.AddGeoAssetsWasmAuthentication"/>,
/// not editing this class.
/// </summary>
internal sealed class EntraCiamWasmAuthenticationProvider : IGeoAuthenticationProvider
{
    public void AddAuthentication(IServiceCollection services, IConfiguration configuration)
    {
        // GeoAssetsServer:ApiScope is a public-repo placeholder ("api://YOUR_SERVER_API_
        // CLIENT_ID/access_as_user") until someone configures a real CIAM app for it — guard on
        // it actually being set rather than requesting a placeholder scope unconditionally,
        // which would break the interactive login itself.
        var serverApiScope = configuration["GeoAssetsServer:ApiScope"];

        // The other APIs' scopes, each another resource than GeoAssetsServer:ApiScope's: GeoAssets.IpBilling.Server's own
        // (XD01-178; blank, the shipped default, = its client uses the kernel's scope, XD01-343) and the
        // GeoAssetsServer:RouteScopes ones (XD01-397, e.g. the NeutralOperator host's). Each one's token is requested on its
        // own (the "GeoAssetsIpBillingServer" client, RouteScopedAuthorizationMessageHandler): a token request carries only
        // one resource's scopes, so they are never added to DefaultAccessTokenScopes. They are asked consent for at sign-in
        // instead, by SignInConsentAuthenticationService (XD01-569) — not MsalProviderOptions.AdditionalScopesToConsent,
        // which the framework's AuthenticationService.js never reads.
        var consentScopes = SignInConsentScopes(configuration, serverApiScope);

        services.AddMsalAuthentication(options =>
        {
            configuration.Bind("AzureAdCiam", options.ProviderOptions.Authentication);
            // Use redirect instead of popup to avoid COOP (Cross-Origin-Opener-Policy)
            // browser restrictions that block window.closed monitoring in popup flow.
            options.ProviderOptions.LoginMode = "redirect";

            // Request the GeoAssets Server API scope at interactive sign-in time. Without
            // this, the resulting refresh token never carries authorization for it, so
            // AuthorizationMessageHandler's later silent token request for that scope (see
            // Program.cs's "GeoAssetsServer" HttpClient registration) 400s against the CIAM
            // token endpoint on every call instead of ever succeeding — CIAM doesn't silently
            // expand a refresh token's scope via the refresh_token grant.
            if (!string.IsNullOrWhiteSpace(serverApiScope))
                options.ProviderOptions.DefaultAccessTokenScopes.Add(serverApiScope);
        })
        // See RolesClaimsPrincipalFactory's doc comment — the default factory doesn't split
        // Entra's array-valued "roles" claim into individual claims.
        .AddAccountClaimsPrincipalFactory<RolesClaimsPrincipalFactory>();

        // The MSAL service AddMsalAuthentication registered, behind its AuthenticationStateProvider registration (the
        // framework resolves IRemoteAuthenticationService the same way), wrapped so every sign-in asks those consents.
        if (consentScopes.Count > 0)
        {
            services.Replace(ServiceDescriptor.Scoped<IRemoteAuthenticationService<RemoteAuthenticationState>>(sp =>
                new SignInConsentAuthenticationService(
                    (IRemoteAuthenticationService<RemoteAuthenticationState>)sp.GetRequiredService<AuthenticationStateProvider>(),
                    consentScopes)));
        }
    }

    /// <summary>
    /// The scopes sign-in asks consent for besides <paramref name="serverApiScope"/>: the IP-billing API's own, then each
    /// <c>GeoAssetsServer:RouteScopes</c> one, without duplicates. Program.cs fails fast on a missing
    /// <c>GeoAssetsServer:BaseUrl</c>; here a missing one just means no route scope.
    /// </summary>
    internal static IReadOnlyList<string> SignInConsentScopes(IConfiguration configuration, string? serverApiScope)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var scopes = new List<string>();
        var ipBillingApiScope = IpBillingServerClientExtensions.OwnApiScope(configuration);
        if (ipBillingApiScope is not null && !string.Equals(ipBillingApiScope, serverApiScope, StringComparison.Ordinal))
            scopes.Add(ipBillingApiScope);

        var serverBaseUrl = configuration["GeoAssetsServer:BaseUrl"];
        if (!string.IsNullOrWhiteSpace(serverBaseUrl))
        {
            var routes = ApiScopeRoutes.FromConfiguration(
                configuration.GetSection("GeoAssetsServer"), new Uri(serverBaseUrl, UriKind.Absolute));
            foreach (var routeScope in routes.AdditionalScopes)
            {
                if (!scopes.Contains(routeScope, StringComparer.Ordinal))
                    scopes.Add(routeScope);
            }
        }

        return scopes.AsReadOnly();
    }
}
