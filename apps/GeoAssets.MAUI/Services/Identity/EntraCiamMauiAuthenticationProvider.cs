using GeoAssets.Identity.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.ApplicationModel;

namespace GeoAssets.MAUI.Services.Identity;

/// <summary>
/// Default <see cref="IGeoAuthenticationProvider"/> (XD01-48/XD01-52) for GeoAssets.MAUI: MSAL.NET's
/// public-client interactive/silent flow against the same Entra External ID (CIAM) tenant as the
/// Web and Server hosts, reading the <c>"AzureAdCiamMaui"</c> section in appsettings.json. Unlike
/// <c>EntraCiamWasmAuthenticationProvider</c> (browser redirect) or
/// <c>EntraCiamServerAuthenticationProvider</c> (bearer-token validation), a native app performs
/// authentication itself via <see cref="Microsoft.Identity.Client.IPublicClientApplication"/> rather than delegating to
/// ASP.NET Core/Blazor WASM authentication middleware — so this registers a <see cref="MauiMsalClient"/> singleton
/// (XD01-573: the public client, or why the settings don't make one) instead of calling an <c>AddXyz</c> auth
/// extension. <see cref="MauiMsalAuthenticationStateProvider"/> drives the actual sign-in/out
/// calls against it.
/// </summary>
internal sealed class EntraCiamMauiAuthenticationProvider : IGeoAuthenticationProvider
{
    public void AddAuthentication(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(_ =>
        {
            // msauth.{ApplicationId}://auth on Android, iOS and Mac Catalyst (XD01-573), the scheme their platform
            // files declare; MSAL's own default there would be msal{ClientId}://auth.
            var settings = MauiMsalSettings.Read(configuration, AppInfo.Current.PackageName);
#if WINDOWS
            return MauiMsalClient.Create(settings, useDefaultRedirectUri: true);
#elif ANDROID
            // Required on Android: AcquireTokenInteractive needs a parent Activity to launch the
            // system-browser sign-in intent from.
            return MauiMsalClient.Create(settings, configurePlatform: builder => builder.WithParentActivityOrWindow(() => Platform.CurrentActivity));
#else
            return MauiMsalClient.Create(settings);
#endif
        });
    }
}
