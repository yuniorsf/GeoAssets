using System.Net.Http.Headers;
using GeoAssets.Identity.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Identity.Client;

namespace GeoAssets.MAUI.Services.Identity;

/// <summary>
/// Attaches a bearer access token (acquired silently via MSAL) to outgoing requests, mirroring
/// the <c>AuthorizationMessageHandler</c> pattern in apps/GeoAssets.Web/Program.cs's
/// "GeoAssetsServer" HttpClient — adapted for MSAL.NET's own account/token cache instead of
/// Blazor WASM's <c>AuthorizationMessageHandler</c> (XD01-52).
///
/// It sends the app's calls to the gateway (<c>GeoAssetsServer:BaseUrl</c>): the REST provider's entries, the
/// descriptor-routed workflow clients and the NeutralOperator vertical's routes among them.
///
/// The token's one scope is <see cref="ApiScopeRoutes.ScopeFor"/>'s for the request (XD01-397): a
/// <c>GeoAssetsServer:RouteScopes</c> entry's under that route on the gateway, else <c>GeoAssetsServer:ApiScope</c>.
/// Only a request under <see cref="ApiScopeRoutes.BaseUrl"/> (the gateway: same scheme, host and effective port; a
/// relative URI is resolved against it) carries a token — any other origin, e.g. a REST or WFS entry on a third-party
/// server, gets none, as on the Web (XD01-580). Without valid <c>AzureAdCiamMaui</c> settings (XD01-573) requests go out
/// without one.
/// The scopes each token was granted are logged at Debug (XD01-403), never the token itself.
/// </summary>
internal sealed partial class MsalAuthorizationHandler(
    MauiMsalClient msal,
    ApiScopeRoutes routes,
    ILogger<MsalAuthorizationHandler> logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var uri = Resolve(request.RequestUri);
        var scope = ScopeFor(uri);
        if (uri is not null && msal.Application is { } app && !string.IsNullOrWhiteSpace(scope))
        {
            var account = (await app.GetAccountsAsync()).FirstOrDefault();
            if (account is not null)
            {
                try
                {
                    var result = await app.AcquireTokenSilent([scope], account).ExecuteAsync(cancellationToken);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", result.AccessToken);
                    LogTokenAttached(logger, uri.AbsolutePath, scope, result.Scopes);
                }
                catch (MsalUiRequiredException ex)
                {
                    LogSilentAcquisitionFailed(logger, scope, ex);
                }
            }
        }

        return await base.SendAsync(request, cancellationToken);
    }

    private Uri? Resolve(Uri? requestUri) =>
        requestUri is null || requestUri.IsAbsoluteUri ? requestUri : new Uri(routes.BaseUrl, requestUri);

    private string? ScopeFor(Uri? uri) =>
        uri is not null && routes.BaseUrl.IsBaseOf(uri) ? routes.ScopeFor(uri) : null;

    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Debug, Message = "Bearer token attached to '{Path}': requested scope '{Scope}', granted scopes '{GrantedScopes}'")]
    private static partial void LogTokenAttached(ILogger logger, string? path, string scope, IEnumerable<string> grantedScopes);

    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "Silent token acquisition failed for '{Scope}' — sending request unauthenticated")]
    private static partial void LogSilentAcquisitionFailed(ILogger logger, string scope, Exception ex);
}
