using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;

namespace GeoAssets.Web.Services;

/// <summary>
/// Loads the server's order types — the ones it registers in code (the NeutralOperator vertical's shared-use types among
/// them, the only ones with a target policy) and the persisted ones — into the <see cref="OrderTypeRegistry"/>, over the
/// built-in defaults <c>AddOrderTypeRegistry</c> seeds.
/// <para><see cref="LoadAsync"/> runs once at startup, before the first render (<c>Program.cs</c>). A session that starts
/// from the sign-in redirect has no token yet then (<see cref="AccessTokenNotAvailableException"/>), and the app moves on
/// to the page it signed in for without reloading — so it kept only the defaults for its whole life, and the create form
/// offered no order type for a map selection (XD01-516). <see cref="LoadOnSignIn"/>, called by <c>App</c> with the
/// <see cref="AuthenticationStateProvider"/> its components see, loads them as soon as the user is signed in: at once
/// when already, else on the next authenticated <see cref="AuthenticationStateProvider.AuthenticationStateChanged"/>.</para>
/// </summary>
internal sealed partial class OrderTypeCatalogLoader(
    OrderTypeRegistry registry, IOrderTypeRepository repository, ILogger<OrderTypeCatalogLoader> logger) : IDisposable
{
    private AuthenticationStateProvider? _authentication;
    private bool _loading;

    /// <summary>Whether the server's order types are in the registry.</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>
    /// Loads the server's order types; without a token yet it logs and leaves the defaults (<see cref="LoadOnSignIn"/>
    /// loads them later). Any other failure propagates, as an invalid target policy does
    /// (<see cref="OrderTypeRegistry.LoadFromAsync"/>).
    /// </summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        try
        {
            await registry.LoadFromAsync(repository, ct).ConfigureAwait(false);
            IsLoaded = true;
            StopWatching();
        }
        catch (AccessTokenNotAvailableException)
        {
            LogNotSignedIn(logger);
        }
    }

    /// <summary>
    /// Loads the server's order types once the user is signed in, unless they already are loaded: checks
    /// <paramref name="authentication"/>'s current state, then each change of it, until a load succeeds. Call once,
    /// from the root component.
    /// </summary>
    public void LoadOnSignIn(AuthenticationStateProvider authentication)
    {
        ArgumentNullException.ThrowIfNull(authentication);
        if (IsLoaded || _authentication is not null) return;

        _authentication = authentication;
        authentication.AuthenticationStateChanged += OnAuthenticationStateChanged;
        _ = LoadIfSignedInAsync(authentication.GetAuthenticationStateAsync());
    }

    public void Dispose() => StopWatching();

    private void OnAuthenticationStateChanged(Task<AuthenticationState> state) => _ = LoadIfSignedInAsync(state);

    /// <summary>Never faults: it runs fire-and-forget from an event, so a failure is logged and the next change retries.</summary>
    private async Task LoadIfSignedInAsync(Task<AuthenticationState> state)
    {
        try
        {
            var current = await state.ConfigureAwait(false);
            if (IsLoaded || _loading || current.User.Identity?.IsAuthenticated != true) return;

            _loading = true;
            try
            {
                await LoadAsync().ConfigureAwait(false);
            }
            finally
            {
                _loading = false;
            }
        }
        catch (Exception ex)
        {
            LogLoadFailed(logger, ex);
        }
    }

    private void StopWatching()
    {
        if (_authentication is null) return;
        _authentication.AuthenticationStateChanged -= OnAuthenticationStateChanged;
        _authentication = null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not load the server's order types — not signed in yet; using the built-in defaults until sign-in.")]
    private static partial void LogNotSignedIn(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not load the server's order types after sign-in; using the built-in defaults.")]
    private static partial void LogLoadFailed(ILogger logger, Exception ex);
}
