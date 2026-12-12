namespace GeoAssets.MAUI.Services.Navigation;

/// <summary>
/// XD01-646: the Back key's decision. Before, Android's Back acted as the web view's history back and left any page — a
/// pole census being filled in was lost that way (XD01-618's run). Now a page holding unsaved input
/// (<see cref="UnsavedInputGuard"/>) asks first; any other page goes back within the app; only the app's root
/// (<see cref="IsRoot"/>) leaves it.
/// </summary>
internal static class BackNavigationPolicy
{
    public static BackNavigationAction Decide(string relativePath, bool hasUnsavedInput)
    {
        if (hasUnsavedInput) return BackNavigationAction.ConfirmLeave;
        return IsRoot(relativePath) ? BackNavigationAction.LeaveApp : BackNavigationAction.GoBack;
    }

    /// <summary>The app's root page — the map, <c>/</c> — ignoring a query string or fragment.</summary>
    public static bool IsRoot(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        var path = relativePath.Split('?', '#')[0].Trim('/');
        return path.Length == 0;
    }
}
