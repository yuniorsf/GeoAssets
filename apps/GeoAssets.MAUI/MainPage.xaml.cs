using GeoAssets.MAUI.Services.Map;

namespace GeoAssets.MAUI;

internal sealed partial class MainPage : ContentPage
{
#if ANDROID
    /// <summary>XD01-646: the Back key's callback, kept alive with the page that registered it.</summary>
    private Java.Lang.Object? _backNavigation;
#endif

    internal MainPage(MauiHostPage hostPage)
    {
        InitializeComponent();
        blazorWebView.HostPageRewrite = hostPage;
#if ANDROID
        // XD01-646: the Back key decides by the page (AndroidBackNavigation), registered after the web view's own handling.
        blazorWebView.BlazorWebViewInitialized += (_, _) =>
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(23) && blazorWebView.Handler?.MauiContext?.Services is { } services)
                _backNavigation = AndroidBackNavigation.Attach(blazorWebView, services);
        };
#endif
    }
}
