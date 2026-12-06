using System.Text.Json;
using GeoAssets.Core.Models;

namespace GeoAssets.Provider.Rest;

/// <summary>
/// A JSON array of features as UTF-8, each feature kept as its slice of the one buffer (XD01-586): the versions
/// <see cref="RestAssetProvider"/> rolls a refused write back to cost no serialization when they are the server's own
/// payload (the catalog it loads) or a body it serializes anyway (a bulk write), and are deserialized only when one is
/// restored. The array is deserialized whole, as before; the slices come from one pass over the bytes
/// (<see cref="Elements"/>) — on WASM a tenth of the deserialization's time, where reading each element on its own
/// would add a quarter to it.
/// </summary>
internal static class FeatureJsonArray
{
    /// <summary>
    /// The features of <paramref name="utf8"/> — a JSON array, or <c>null</c> for none — each with its slice of it; a
    /// <c>null</c> element is skipped.
    /// </summary>
    /// <exception cref="JsonException">The body is not a JSON array of features.</exception>
    public static List<(GeoFeature Feature, ReadOnlyMemory<byte> Json)> Read(ReadOnlyMemory<byte> utf8, JsonSerializerOptions options)
    {
        EnsureNoComments(options);
        var features = JsonSerializer.Deserialize<GeoFeature?[]>(utf8.Span, options);
        var read = new List<(GeoFeature, ReadOnlyMemory<byte>)>(features?.Length ?? 0);
        if (features is null) return read;

        var elements = Elements(utf8.Span);
        if (elements.Count != features.Length)
            throw new JsonException($"Expected {features.Length} elements in the array of features, found {elements.Count}.");
        for (var i = 0; i < features.Length; i++)
        {
            if (features[i] is { } feature)
                read.Add((feature, utf8[elements[i].Start..elements[i].End]));
        }
        return read;
    }

    /// <summary><paramref name="features"/> serialized once, with each one's slice of the body, in order.</summary>
    public static (byte[] Body, ReadOnlyMemory<byte>[] Slices) Write(IReadOnlyList<GeoFeature> features, JsonSerializerOptions options)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(features, options);
        var elements = Elements(body);
        var slices = new ReadOnlyMemory<byte>[elements.Count];
        for (var i = 0; i < slices.Length; i++)
            slices[i] = body.AsMemory(elements[i].Start, elements[i].End - elements[i].Start);
        return (body, slices);
    }

    /// <summary>
    /// The bounds of each element of the top-level array of <paramref name="json"/> — already valid JSON, read by the
    /// serializer — in order: commas and the closing bracket at the array's own depth, outside strings, end them.
    /// </summary>
    private static List<(int Start, int End)> Elements(ReadOnlySpan<byte> json)
    {
        var elements = new List<(int Start, int End)>();
        int depth = 0, start = -1, end = -1;
        var inString = false;
        for (var i = 0; i < json.Length; i++)
        {
            var b = json[i];
            if (inString)
            {
                if (b == (byte)'\\') i++;
                else if (b == (byte)'"')
                {
                    inString = false;
                    end = i + 1;
                }
                continue;
            }
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') continue;
            if (depth == 1 && b is (byte)',' or (byte)']')
            {
                if (start >= 0) elements.Add((start, end));
                if (b == (byte)']') break;
                start = -1;
                continue;
            }
            if (depth == 1 && start < 0) start = i;
            switch (b)
            {
                case (byte)'"': inString = true; break;
                case (byte)'{' or (byte)'[': depth++; break;
                case (byte)'}' or (byte)']': depth--; break;
            }
            end = i + 1;
        }
        return elements;
    }

    /// <summary><see cref="Elements"/> does not read comments; the provider's options never allow them.</summary>
    private static void EnsureNoComments(JsonSerializerOptions options)
    {
        if (options.ReadCommentHandling != JsonCommentHandling.Disallow)
            throw new NotSupportedException("Reading an array of features with comments is not supported.");
    }
}
