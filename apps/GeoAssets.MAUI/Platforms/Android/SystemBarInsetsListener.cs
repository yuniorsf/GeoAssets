using AndroidX.Core.View;
using View = Android.Views.View;

namespace GeoAssets.MAUI;

/// <summary>
/// XD01-646: keeps the app off the system bars. The window draws edge to edge (under the status and navigation bars), so
/// the top bar and the bottom of pages sat behind them on XD01-618's tablet; this pads the activity's content view by the
/// system bars and display cutout — and the keyboard, while it's shown — and consumes the insets, so nothing below pads
/// them again. Portrait and landscape alike: insets arrive again on every change.
/// </summary>
internal sealed class SystemBarInsetsListener : Java.Lang.Object, IOnApplyWindowInsetsListener
{
    /// <summary>Stateless, so one serves every activity for the app's lifetime.</summary>
    private static readonly SystemBarInsetsListener Instance = new();

    public static void Apply(Android.App.Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (activity.FindViewById(Android.Resource.Id.Content) is { } content)
            ViewCompat.SetOnApplyWindowInsetsListener(content, Instance);
    }

    public WindowInsetsCompat? OnApplyWindowInsets(View? v, WindowInsetsCompat? insets)
    {
        if (v is null || insets is null) return insets;

        var bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars() | WindowInsetsCompat.Type.DisplayCutout());
        var keyboard = insets.GetInsets(WindowInsetsCompat.Type.Ime());
        v.SetPadding(bars!.Left, bars.Top, bars.Right, Math.Max(bars.Bottom, keyboard!.Bottom));
        return WindowInsetsCompat.Consumed!;
    }
}
