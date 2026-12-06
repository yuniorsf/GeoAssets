using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace GeoAssets.Provider.Rest;

/// <summary>
/// The check a raw <c>features/bounds</c> page passes before it is handed to the map's script unread (XD01-547): not an
/// HTML page (a proxy's or a login page answered with <c>200</c>), and one complete, well-formed JSON array. The body's
/// structure is checked by a <see cref="Utf8JsonReader"/> pass over the bytes received (XD01-587) — a forward-only
/// tokenizer that builds no document and no feature, so the map's script still parses the page only once — which
/// refuses a body cut off mid-document even when what is left still ends in <c>]</c> (a response framed as complete —
/// a connection-close-delimited body, a proxy re-framing a cut upstream answer — whose document is not; a body shorter
/// than its <c>Content-Length</c> or missing its last chunk is already the HTTP client's failure). A UTF-8 byte-order mark
/// is dropped and a declared non-UTF-8 charset honoured, as <see cref="HttpContent.ReadAsStringAsync()"/> would, and
/// any non-HTML media type a server labels JSON with (<c>application/json</c>, a charset parameter,
/// <c>text/plain</c>) is accepted. A refused page is an <see cref="InvalidDataException"/>, which
/// <see cref="RestProviderFailure"/> translates as an invalid response.
/// </summary>
internal static class RestViewportResponse
{
    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    /// <summary>The text of <paramref name="body"/>, answered as <paramref name="contentType"/>; throws an
    /// <see cref="InvalidDataException"/> unless it is a JSON array of features to hand on.</summary>
    public static string ReadFeatureArray(MediaTypeHeaderValue? contentType, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (IsHtml(contentType?.MediaType))
            throw new InvalidDataException($"An HTML page ({contentType!.MediaType}), not the JSON array of features expected.");

        if (DeclaredEncoding(contentType?.CharSet) is { } declared)
        {
            var text = declared.GetString(body).TrimStart('﻿');
            EnsureFeatureArray(Encoding.UTF8.GetBytes(text));
            return text;
        }

        var utf8 = body.AsSpan();
        if (utf8.StartsWith(Utf8Bom)) utf8 = utf8[Utf8Bom.Length..];
        EnsureFeatureArray(utf8);
        return Encoding.UTF8.GetString(utf8);
    }

    private static void EnsureFeatureArray(ReadOnlySpan<byte> utf8)
    {
        var reader = new Utf8JsonReader(utf8);
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
                throw new InvalidDataException("Not the JSON array of features expected.");
            reader.Skip();
            if (reader.Read())
                throw new InvalidDataException("Not the JSON array of features expected: content follows the array.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Not the JSON array of features expected: the document is malformed or cut off. {ex.Message}", ex);
        }
    }

    /// <summary>The charset a server declared when it is not UTF-8 (the default, and what the kernel sends); an unknown
    /// one is an invalid response.</summary>
    private static Encoding? DeclaredEncoding(string? charset)
    {
        var name = charset?.Trim().Trim('"');
        if (string.IsNullOrEmpty(name)
            || string.Equals(name, "utf-8", StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, "utf8", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            return Encoding.GetEncoding(name);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException($"An unknown character set ({name}), not the JSON array of features expected.", ex);
        }
    }

    private static bool IsHtml(string? mediaType) =>
        string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
}
