namespace GeoAssets.Shared.Localization;

/// <summary>XD01-647: where a device keeps the user's chosen culture (MAUI: <c>Preferences</c>); null = never chosen.</summary>
public interface ICulturePreferenceStore
{
    string? Get();

    void Set(string cultureName);
}
