using System.Globalization;

namespace GeoAssets.Shared.Localization;

/// <summary>
/// The one rule mapping a requested culture name to a supported one, shared by the Web's <see cref="BlazorCultureService"/>
/// and the device's <see cref="DeviceCultureService"/> (XD01-647): the exact name, else the supported culture whose language
/// it starts with (<c>pt-BR</c> → <c>pt</c>), else the default.
/// </summary>
public static class LocalizationCultures
{
    public static CultureInfo Resolve(string? name, IReadOnlyList<CultureInfo> supported, string defaultCulture)
    {
        ArgumentNullException.ThrowIfNull(supported);
        if (string.IsNullOrWhiteSpace(name)) return new CultureInfo(defaultCulture);

        return supported.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? supported.FirstOrDefault(c => name.StartsWith(c.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase))
            ?? new CultureInfo(defaultCulture);
    }
}
