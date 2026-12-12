using AndroidX.Activity;
using GeoAssets.Core.Localization;
using GeoAssets.MAUI.Services.Navigation;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebView.Maui;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace GeoAssets.MAUI;

/// <summary>
/// XD01-646: the Android Back key, decided by <see cref="BackNavigationPolicy"/> instead of the web view's own history
/// back. Registered once the <see cref="BlazorWebView"/> is initialized (<see cref="Attach"/>), after the web view's own
/// back handling, so this callback runs first: a page holding unsaved input (<see cref="UnsavedInputGuard"/>) asks before
/// it is left, any other page goes back within the app (the page's history), and the app's root moves the app to the
/// background, signed in.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("android23.0")]
internal sealed partial class AndroidBackNavigation(
    ComponentActivity activity, BlazorWebView view, UnsavedInputGuard guard, ILogger<AndroidBackNavigation> logger)
    : OnBackPressedCallback(true)
{
    /// <summary>Registers the callback on the current activity and answers it, for its owner to keep; null without one.</summary>
    public static AndroidBackNavigation? Attach(BlazorWebView view, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(services);
        if (Platform.CurrentActivity is not ComponentActivity activity) return null;

        var callback = new AndroidBackNavigation(
            activity, view, services.GetRequiredService<UnsavedInputGuard>(), services.GetRequiredService<ILogger<AndroidBackNavigation>>());
        activity.OnBackPressedDispatcher.AddCallback(activity, callback);
        return callback;
    }

    public override void HandleOnBackPressed() => _ = HandleAsync();

    private async Task HandleAsync()
    {
        try
        {
            var path = "/";
            IJsonStringLocalizer? localizer = null;
            await view.TryDispatchAsync(services =>
            {
                var navigation = services.GetRequiredService<NavigationManager>();
                path = navigation.ToBaseRelativePath(navigation.Uri);
                localizer = services.GetService<IJsonStringLocalizer>();
            }).ConfigureAwait(true);

            switch (BackNavigationPolicy.Decide(path, guard.HasUnsavedInput))
            {
                case BackNavigationAction.ConfirmLeave:
                    if (await ConfirmLeaveAsync(localizer).ConfigureAwait(true))
                    {
                        guard.ReleaseAll();
                        await GoBackAsync().ConfigureAwait(true);
                    }
                    break;
                case BackNavigationAction.GoBack:
                    await GoBackAsync().ConfigureAwait(true);
                    break;
                default:
                    activity.MoveTaskToBack(true);
                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or JSException or ObjectDisposedException)
        {
            LogBackFailed(logger, ex);
        }
    }

    private static Task<bool> ConfirmLeaveAsync(IJsonStringLocalizer? localizer)
    {
        var windows = Application.Current?.Windows;
        var page = windows is { Count: > 0 } ? windows[0].Page : null;
        if (page is null) return Task.FromResult(true);

        return page.DisplayAlertAsync(
            Text(localizer, "app.back.unsavedTitle", "Leave this page?"),
            Text(localizer, "app.back.unsavedMessage", "What you entered on this page hasn't been saved and will be lost."),
            Text(localizer, "app.back.leave", "Leave"),
            Text(localizer, "app.back.stay", "Stay"));
    }

    private static string Text(IJsonStringLocalizer? localizer, string key, string fallback)
    {
        var text = localizer?[key];
        return string.IsNullOrEmpty(text) || string.Equals(text, key, StringComparison.Ordinal) ? fallback : text;
    }

    private Task<bool> GoBackAsync() =>
        view.TryDispatchAsync(services => _ = services.GetRequiredService<IJSRuntime>().InvokeVoidAsync("history.back").AsTask());

    [LoggerMessage(Level = LogLevel.Warning, Message = "The Back key could not be handled")]
    private static partial void LogBackFailed(ILogger logger, Exception exception);
}
