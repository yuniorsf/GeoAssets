using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace GeoAssets.Shared.Services;

/// <summary>
/// The inline CSS of a tinted icon (XD01-510) outside the map — the legend's swatches and the style drawer's preview: an
/// element filled with a color, the icon its mask (<c>mask-image</c>, and <c>-webkit-mask-image</c>), so the icon shows as a
/// single-color silhouette as the map draws it. The URL must be one <see cref="MarkerIconOrigins.Resolve"/> gave.
/// </summary>
public static class TintedIconCss
{
    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdefABCDEF");

    /// <summary>
    /// <c>background-color</c> <paramref name="color"/> (a <c>#rgb</c>, <c>#rgba</c>, <c>#rrggbb</c> or <c>#rrggbbaa</c> hex
    /// color, else <c>currentColor</c>) and the mask of <paramref name="iconUrl"/> (an absolute URL; its quotes, backslashes
    /// and line breaks percent-encoded so it can't leave the CSS string).
    /// </summary>
    public static string Style(Uri iconUrl, string? color)
    {
        ArgumentNullException.ThrowIfNull(iconUrl);
        var fill = IsHexColor(color) ? color : "currentColor";
        var mask = $"url(\"{Escape(iconUrl.AbsoluteUri)}\")";
        return $"background-color:{fill};-webkit-mask-image:{mask};mask-image:{mask}";
    }

    private static string Escape(string url)
    {
        var text = new StringBuilder(url.Length);
        foreach (var c in url)
        {
            var encoded = c switch
            {
                '"' => "%22",
                '\\' => "%5C",
                '\n' => "%0A",
                '\r' => "%0D",
                '\f' => "%0C",
                _ => null,
            };
            if (encoded is null) text.Append(c);
            else text.Append(encoded);
        }

        return text.ToString();
    }

    private static bool IsHexColor([NotNullWhen(true)] string? color) =>
        color is { Length: 4 or 5 or 7 or 9 } && color[0] == '#' && !color.AsSpan(1).ContainsAnyExcept(HexDigits);
}
