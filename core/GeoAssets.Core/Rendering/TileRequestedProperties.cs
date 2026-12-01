namespace GeoAssets.Core.Rendering;

/// <summary>
/// The custom attributes a vector tile is asked to carry beyond those its layer rules read (XD01-512): the <c>props</c> query
/// parameter of a vector tile URL — comma-separated keys of 1 to <see cref="MaxKeyLength"/> of <c>A-Z a-z 0-9 _ . : -</c>, at
/// most the server's maximum (<see cref="DefaultMaxCount"/> by default). Its canonical form (<see cref="Canonical"/>) drops
/// <see cref="Reserved"/> names, removes duplicates and sorts ordinally, so the same list in another order is the same
/// request — and the same tile cache entry (<see cref="TileCacheKey.Properties"/>). Shared by the kernel's tile endpoint and
/// the map client, which computes the list a Project needs.
/// </summary>
public static class TileRequestedProperties
{
    /// <summary>The query parameter.</summary>
    public const string QueryParameter = "props";

    /// <summary>The longest a key may be.</summary>
    public const int MaxKeyLength = 64;

    /// <summary>The default most keys one tile may ask for (<c>GeoAssets:Tiles:MaxRequestedProperties</c>).</summary>
    public const int DefaultMaxCount = 8;

    /// <summary>The separator of the keys in the parameter and in <see cref="Format"/>.</summary>
    public const char Separator = ',';

    /// <summary>The properties every discrete tile feature carries: asking for one is ignored.</summary>
    public static IReadOnlyList<string> Reserved { get; } = ["id", "name", "assetTypeId", "layerId"];

    /// <summary>Whether <paramref name="key"/> may be asked for: 1 to <see cref="MaxKeyLength"/> of <c>A-Z a-z 0-9 _ . : -</c>.</summary>
    public static bool IsValidKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > MaxKeyLength) return false;
        foreach (var c in key)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '.' or ':' or '-')) return false;
        }

        return true;
    }

    /// <summary>Whether <paramref name="key"/> is one of <see cref="Reserved"/> (ordinal).</summary>
    public static bool IsReserved(string key) => Reserved.Contains(key, StringComparer.Ordinal);

    /// <summary>
    /// The canonical list of <paramref name="keys"/>: each trimmed, those that are blank, invalid or <see cref="Reserved"/>
    /// dropped, de-duplicated and ordinal-sorted.
    /// </summary>
    public static IReadOnlyList<string> Canonical(IEnumerable<string?> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return [.. keys
            .Select(k => k?.Trim())
            .Where(k => IsValidKey(k) && !IsReserved(k!))
            .Select(k => k!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The canonical keys of the <c>props</c> parameter's <paramref name="values"/> (one per occurrence; each split on
    /// <see cref="Separator"/>): none for no or empty values. Refused (<paramref name="error"/>) when an item is empty or
    /// breaks <see cref="IsValidKey"/>, or when more than <paramref name="maxCount"/> distinct non-reserved keys remain.
    /// </summary>
    public static bool TryParse(IEnumerable<string?> values, int maxCount, out IReadOnlyList<string> keys, out TilePropertyRequestError error)
    {
        ArgumentNullException.ThrowIfNull(values);
        keys = [];
        var items = new List<string>();
        foreach (var value in values)
        {
            if (string.IsNullOrEmpty(value)) continue;
            foreach (var item in value.Split(Separator))
            {
                if (!IsValidKey(item))
                {
                    error = TilePropertyRequestError.InvalidKey;
                    return false;
                }

                items.Add(item);
            }
        }

        var canonical = Canonical(items);
        if (canonical.Count > maxCount)
        {
            error = TilePropertyRequestError.TooMany;
            return false;
        }

        keys = canonical;
        error = TilePropertyRequestError.None;
        return true;
    }

    /// <summary>The parameter's value for <paramref name="keys"/> (as given): joined by <see cref="Separator"/>; empty for none.</summary>
    public static string Format(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return string.Join(Separator, keys);
    }
}
