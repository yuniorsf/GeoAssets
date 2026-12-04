using System.Net.Http.Headers;

namespace GeoAssets.Provider.Rest;

/// <summary>
/// The check a raw <c>features/bounds</c> page passes before it is handed to the map's script unread (XD01-547): not an
/// HTML page (a proxy's or a login page answered with <c>200</c>), and a JSON array — its first character past any
/// byte-order mark and whitespace a <c>[</c> and its last a <c>]</c>, so a body cut off mid-document is refused too. The
/// body is sniffed rather than parsed, so the map still parses it once,
/// and any non-HTML media type a server labels JSON with (<c>application/json</c>, a charset parameter,
/// <c>text/plain</c>) is accepted. A refused page is an <see cref="InvalidDataException"/>, which
/// <see cref="RestProviderFailure"/> translates as an invalid response.
/// </summary>
internal static class RestViewportResponse
{
    /// <summary>Throws an <see cref="InvalidDataException"/> unless <paramref name="body"/>, answered as
    /// <paramref name="contentType"/>, is a JSON array of features to hand on.</summary>
    public static void EnsureFeatureArray(MediaTypeHeaderValue? contentType, string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (IsHtml(contentType?.MediaType))
            throw new InvalidDataException($"An HTML page ({contentType!.MediaType}), not the JSON array of features expected.");
        if (FirstSignificant(body) != '[' || LastSignificant(body) != ']')
            throw new InvalidDataException("Not the JSON array of features expected.");
    }

    private static bool IsHtml(string? mediaType) =>
        string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase);

    private static char? FirstSignificant(string body)
    {
        foreach (var c in body)
        {
            if (c != '\uFEFF' && !char.IsWhiteSpace(c)) return c;
        }

        return null;
    }

    private static char? LastSignificant(string body)
    {
        for (var i = body.Length - 1; i >= 0; i--)
        {
            if (!char.IsWhiteSpace(body[i])) return body[i];
        }

        return null;
    }
}
