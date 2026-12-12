using GeoAssets.Shared.Localization;

namespace GeoAssets.MAUI.Services.Localization;

/// <summary>XD01-647: the user's chosen culture, kept in the app's <see cref="Preferences"/>.</summary>
internal sealed class PreferencesCulturePreferenceStore : ICulturePreferenceStore
{
    private const string Key = "geoassets.culture";

    public string? Get() => Preferences.Default.Get<string?>(Key, null);

    public void Set(string cultureName) => Preferences.Default.Set(Key, cultureName);
}
