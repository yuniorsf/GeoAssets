using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml.Linq;

namespace GeoAssets.Provider.WFS;

/// <summary>
/// The checks a WFS service's answers pass before they are read (XD01-547), tolerant of what real servers send —
/// GeoServer, MapServer and others label capabilities <c>text/xml</c>, <c>application/xml</c> or a vendor type, often
/// with a charset parameter, so the media type refuses only HTML and the document itself is sniffed: capabilities are a
/// <c>WFS_Capabilities</c> root of any WFS version, a <c>GetFeature</c> answer a GeoJSON object whose <c>features</c>,
/// when present, is an array. A refused answer is an <see cref="InvalidDataException"/>, which
/// <see cref="WfsProviderFailure"/> translates as an invalid response.
/// </summary>
internal static class WfsResponse
{
    private const string CapabilitiesRoot = "WFS_Capabilities";
    private const int MaxQuotedLength = 64;

    /// <summary>Throws an <see cref="InvalidDataException"/> when <paramref name="contentType"/> is HTML — a proxy's or a
    /// login page answered with <c>200</c> where <paramref name="expected"/> was asked for.</summary>
    public static void EnsureNotHtml(MediaTypeHeaderValue? contentType, string expected)
    {
        var mediaType = contentType?.MediaType;
        if (string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"An HTML page ({mediaType}) answered instead of {expected}.");
    }

    /// <summary>Throws an <see cref="InvalidDataException"/> unless <paramref name="document"/>'s root is
    /// <c>WFS_Capabilities</c> (any namespace, so any WFS version), naming what it is instead: an HTML page, an OGC
    /// exception report and its code, or another document.</summary>
    public static void EnsureCapabilities(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = document.Root;
        var name = root?.Name.LocalName;
        if (string.Equals(name, CapabilitiesRoot, StringComparison.Ordinal)) return;

        if (string.Equals(name, "html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("An HTML page answered instead of WFS capabilities.");

        if (name is "ExceptionReport" or "ServiceExceptionReport")
        {
            var code = root!.Descendants()
                .Select(e => e.Attribute("exceptionCode")?.Value ?? e.Attribute("code")?.Value)
                .FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));
            throw new InvalidDataException(code is null
                ? "An OGC exception report answered instead of WFS capabilities."
                : $"An OGC exception report ({Quoted(code)}) answered instead of WFS capabilities.");
        }

        throw new InvalidDataException($"A '{Quoted(name ?? string.Empty)}' document answered instead of WFS capabilities.");
    }

    /// <summary>The <c>features</c> array of a GetFeature answer's <paramref name="root"/>, or <c>null</c> when it has none;
    /// an <see cref="InvalidDataException"/> when the root is not a JSON object or its <c>features</c> not an array.</summary>
    public static JsonElement? FeaturesOf(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"A JSON {KindOf(root)} answered instead of a GeoJSON FeatureCollection.");
        if (!root.TryGetProperty("features", out var features))
            return null;
        if (features.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"The GeoJSON FeatureCollection's features is a JSON {KindOf(features)}, not an array.");
        return features;
    }

    private static string KindOf(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => "object",
        JsonValueKind.Array => "array",
        JsonValueKind.String => "string",
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Null => "null",
        _ => "value",
    };

    private static string Quoted(string value) => value.Length <= MaxQuotedLength ? value : value[..MaxQuotedLength] + "…";
}
