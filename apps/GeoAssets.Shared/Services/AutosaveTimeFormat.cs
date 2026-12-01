namespace GeoAssets.Shared.Services;

/// <summary>How the top bar shows an autosave's time (XD01-506): <c>HH:mm</c> in the clock's local time zone.</summary>
public static class AutosaveTimeFormat
{
    /// <summary><paramref name="timestamp"/> as <c>HH:mm</c> in <paramref name="localZone"/>, formatted with <paramref name="format"/>.</summary>
    public static string Format(DateTimeOffset timestamp, TimeZoneInfo localZone, IFormatProvider format)
    {
        ArgumentNullException.ThrowIfNull(localZone);
        return TimeZoneInfo.ConvertTime(timestamp, localZone).ToString("HH:mm", format);
    }
}
