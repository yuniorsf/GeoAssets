using Android.App;
using Android.Content;
using Microsoft.Identity.Client;

namespace GeoAssets.MAUI;

/// <summary>
/// Takes the system browser's sign-in redirect (<c>msauth.com.geoassets.app://auth</c>, the redirect URI MauiMsalSettings
/// gives MSAL.NET on every mobile platform, XD01-573) back into MSAL. MSAL.NET's own <see cref="BrowserTabActivity"/> has
/// a generated Java name (crc…), so the manifest can't name it; this subclass declares the activity and its intent filter
/// through attributes, and the build writes them into the manifest with the right name (XD01-621).
/// </summary>
[Activity(Exported = true)]
[IntentFilter(
    [Intent.ActionView],
    Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataScheme = "msauth.com.geoassets.app",
    DataHost = "auth")]
internal sealed class MsalRedirectActivity : BrowserTabActivity;
