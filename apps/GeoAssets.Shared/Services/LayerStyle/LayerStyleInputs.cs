using System.Globalization;

namespace GeoAssets.Shared.Services.LayerStyle;

/// <summary>Parses and formats the style drawer's form values (XD01-506) — invariant culture, as HTML inputs send them.</summary>
public static class LayerStyleInputs
{
    /// <summary>The color an <c>&lt;input type="color"&gt;</c> shows for <paramref name="color"/>: itself when it is <c>#rrggbb</c>
    /// (or <c>#rgb</c>, expanded), else <paramref name="fallback"/>.</summary>
    public static string ColorValue(string? color, string fallback = LayerStylePalettes.FallbackColor)
    {
        var value = color?.Trim() ?? string.Empty;
        if (IsHex(value, 6)) return value;
        if (IsHex(value, 3)) return string.Concat("#", value[1], value[1], value[2], value[2], value[3], value[3]);
        return fallback;
    }

    /// <summary>The number in <paramref name="value"/> (an input's raw value); <c>null</c> when blank or not a number.</summary>
    public static double? Number(object? value)
    {
        var text = value?.ToString();
        return !string.IsNullOrWhiteSpace(text)
               && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
               && double.IsFinite(number)
            ? number
            : null;
    }

    /// <summary>The whole number in <paramref name="value"/>; <c>null</c> when blank or not one.</summary>
    public static int? WholeNumber(object? value) =>
        Number(value) is { } number ? (int)Math.Round(number, MidpointRounding.AwayFromZero) : null;

    /// <summary><paramref name="value"/> as an input's value (invariant); empty for <c>null</c>.</summary>
    public static string Format(double? value) =>
        value is { } v ? Math.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture) : string.Empty;

    /// <summary>A checkbox's value.</summary>
    public static bool Checked(object? value) =>
        value is bool b ? b : bool.TryParse(value?.ToString(), out var parsed) && parsed;

    private static bool IsHex(string value, int digits) =>
        value.Length == digits + 1 && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit);
}
