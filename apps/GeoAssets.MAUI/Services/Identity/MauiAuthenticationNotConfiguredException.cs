namespace GeoAssets.MAUI.Services.Identity;

/// <summary>
/// Thrown when sign-in is attempted while the <c>AzureAdCiamMaui</c> settings are missing or invalid (XD01-573): the app
/// starts and shows its sign-in page without them, and only signing in fails, with this message.
/// </summary>
internal sealed class MauiAuthenticationNotConfiguredException : InvalidOperationException
{
    public MauiAuthenticationNotConfiguredException()
    {
    }

    public MauiAuthenticationNotConfiguredException(string message) : base(message)
    {
    }

    public MauiAuthenticationNotConfiguredException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
