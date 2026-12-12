using GeoAssets.MAUI.Services.Identity;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.MAUI.Pages;

public sealed partial class MauiLogin
{
    [Inject] private MauiMsalAuthenticationStateProvider AuthStateProvider { get; set; } = default!;

    private bool _signingIn;
    private string? _errorMessage;

    private async Task SignInAsync()
    {
        _signingIn = true;
        _errorMessage = null;
        try
        {
            await AuthStateProvider.SignInInteractiveAsync();
        }
        catch (MauiAuthenticationNotConfiguredException ex)
        {
            _errorMessage = L.GetString("login.error.notConfigured", ex.Message);
        }
        catch (Exception ex)
        {
            _errorMessage = L.GetString("login.error.failed", ex.Message);
        }
        finally
        {
            _signingIn = false;
        }
    }
}
