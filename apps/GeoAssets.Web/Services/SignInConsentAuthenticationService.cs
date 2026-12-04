using Microsoft.AspNetCore.Components.WebAssembly.Authentication;

namespace GeoAssets.Web.Services;

/// <summary>
/// Asks consent at sign-in for the scopes of the APIs other than the kernel's (XD01-569) — the IP-billing API's
/// (<c>GeoAssetsIpBillingServer:ApiScope</c>) and the <c>GeoAssetsServer:RouteScopes</c> ones (e.g. NeutralOperator's).
/// The framework's MSAL interop (<c>AuthenticationService.js</c>) signs in with <c>DefaultAccessTokenScopes</c> only and
/// never reads <c>MsalProviderOptions.AdditionalScopesToConsent</c>; what it does pass on is the sign-in's
/// <see cref="InteractiveRequestOptions"/> additional parameters, spread into MSAL.js' <c>loginRedirect</c> request. So this
/// decorator of the MSAL <see cref="IRemoteAuthenticationService{TRemoteAuthenticationState}"/> adds the scopes to every
/// sign-in — whichever page started it, or none (a direct <c>/authentication/login</c>) — as MSAL.js'
/// <c>extraScopesToConsent</c>: the authorize request names them next to the kernel's, while the code is still redeemed
/// for <c>DefaultAccessTokenScopes</c> only (one resource per token request, as Entra requires). Each API's token is then
/// requested on its own (<see cref="RouteScopedAuthorizationMessageHandler"/>, the IP-billing client), against a grant
/// that covers it on any OIDC provider, not only on Entra, whose refresh tokens are multi-resource.
/// A sign-in that already names <c>extraScopesToConsent</c> keeps its own; token (<see cref="InteractionType.GetToken"/>)
/// requests are passed on unchanged.
/// </summary>
internal sealed class SignInConsentAuthenticationService : IRemoteAuthenticationService<RemoteAuthenticationState>
{
    /// <summary>MSAL.js' request member for the scopes of other resources to consent to at sign-in.</summary>
    public const string ExtraScopesToConsentParameter = "extraScopesToConsent";

    private readonly IRemoteAuthenticationService<RemoteAuthenticationState> _inner;
    private readonly string[] _scopes;

    public SignInConsentAuthenticationService(
        IRemoteAuthenticationService<RemoteAuthenticationState> inner, IReadOnlyCollection<string> scopes)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(scopes);
        _inner = inner;
        _scopes = [.. scopes];
    }

    /// <summary>The scopes every sign-in asks consent for.</summary>
    public IReadOnlyList<string> Scopes => _scopes;

    public Task<RemoteAuthenticationResult<RemoteAuthenticationState>> SignInAsync(
        RemoteAuthenticationContext<RemoteAuthenticationState> context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (_scopes.Length > 0)
        {
            context.InteractiveRequest ??= new InteractiveRequestOptions
            {
                Interaction = InteractionType.SignIn,
                ReturnUrl = context.State?.ReturnUrl ?? "",
            };
            if (context.InteractiveRequest.Interaction == InteractionType.SignIn)
                context.InteractiveRequest.TryAddAdditionalParameter(ExtraScopesToConsentParameter, _scopes);
        }

        return _inner.SignInAsync(context);
    }

    public Task<RemoteAuthenticationResult<RemoteAuthenticationState>> CompleteSignInAsync(
        RemoteAuthenticationContext<RemoteAuthenticationState> context) => _inner.CompleteSignInAsync(context);

    public Task<RemoteAuthenticationResult<RemoteAuthenticationState>> SignOutAsync(
        RemoteAuthenticationContext<RemoteAuthenticationState> context) => _inner.SignOutAsync(context);

    public Task<RemoteAuthenticationResult<RemoteAuthenticationState>> CompleteSignOutAsync(
        RemoteAuthenticationContext<RemoteAuthenticationState> context) => _inner.CompleteSignOutAsync(context);
}
