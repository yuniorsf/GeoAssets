using GeoAssets.Shared.Interfaces;

namespace GeoAssets.MAUI.Services;

/// <summary>
/// The app's <see cref="IMapToolPreferenceStore"/> (XD01-687): the map tool bar's remembered choices live in the app's
/// <see cref="IPreferences"/> (<see cref="Preferences.Default"/>) rather than in the web view's local storage, which a
/// device may clear with the web view's data.
/// </summary>
internal sealed class MauiMapToolPreferenceStore(IPreferences preferences) : IMapToolPreferenceStore
{
    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(preferences.Get<string?>(key, null));
    }

    public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);
        cancellationToken.ThrowIfCancellationRequested();
        preferences.Set(key, value);
        return Task.CompletedTask;
    }
}
