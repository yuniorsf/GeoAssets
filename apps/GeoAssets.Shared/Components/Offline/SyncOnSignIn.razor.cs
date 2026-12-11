using GeoAssets.Shared.Services.Offline;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace GeoAssets.Shared.Components.Offline;

/// <summary>
/// XD01-644: the start-up sync. Placed under the app's <c>CascadingAuthenticationState</c> (MAUI's <c>WebApp</c>), it asks
/// <see cref="OfflineSyncCoordinator"/> for its sign-in sync as soon as the user is authenticated — at launch with a
/// cached account, or after an interactive sign-in. The coordinator runs it once per app run; the run continues in the
/// background and never blocks the page.
/// </summary>
public partial class SyncOnSignIn
{
    [CascadingParameter] private Task<AuthenticationState>? AuthenticationState { get; set; }

    [Inject] private OfflineSyncCoordinator Coordinator { get; set; } = null!;

    protected override async Task OnParametersSetAsync()
    {
        if (AuthenticationState is null) return;

        var state = await AuthenticationState;
        if (state.User.Identity?.IsAuthenticated == true)
            _ = Coordinator.TryStartSignInSync(out _);
    }
}
