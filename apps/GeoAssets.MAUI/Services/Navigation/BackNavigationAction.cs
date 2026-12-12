namespace GeoAssets.MAUI.Services.Navigation;

/// <summary>XD01-646: what the device's Back key does on the current page (<see cref="BackNavigationPolicy"/>).</summary>
internal enum BackNavigationAction
{
    /// <summary>A page holds input not saved yet: ask before leaving it.</summary>
    ConfirmLeave,

    /// <summary>Go back within the app.</summary>
    GoBack,

    /// <summary>On the app's root: leave the app (it stays in the background, signed in).</summary>
    LeaveApp,
}
