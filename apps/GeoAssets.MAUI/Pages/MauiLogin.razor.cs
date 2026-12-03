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
            _errorMessage = $"El inicio de sesión no está configurado en esta instalación: {ex.Message}";
        }
        catch (Exception ex)
        {
            _errorMessage = $"Error al iniciar sesión: {ex.Message}";
        }
        finally
        {
            _signingIn = false;
        }
    }
}
