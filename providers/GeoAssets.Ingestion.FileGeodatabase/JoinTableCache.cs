using System.Globalization;
using GeoAssets.Ingestion.Profiles;
using OSGeo.OGR;

namespace GeoAssets.Ingestion.FileGeodatabase;

/// <summary>
/// XD01-455: the rows of the small tables a source joins onto its records, loaded once per (container, join): each
/// row's <see cref="TableJoin.Fields"/> keyed by the text of its <see cref="TableJoin.KeyField"/> (the first row of a
/// key wins; rows without one are skipped). A table missing from the container joins nothing.
/// </summary>
internal sealed class JoinTableCache
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> NoRows =
        new Dictionary<string, IReadOnlyDictionary<string, object?>>(StringComparer.Ordinal);

    private readonly Lock _sync = new();
    private readonly Dictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>> _tables = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> Load(GdbDataSource gdb, TableJoin join)
    {
        ArgumentNullException.ThrowIfNull(gdb);
        ArgumentNullException.ThrowIfNull(join);
        var cacheKey = string.Join('\u001f', [Path.GetFullPath(gdb.Path), join.Table, join.KeyField, .. join.Fields]);
        lock (_sync)
        {
            if (!_tables.TryGetValue(cacheKey, out var rows))
            {
                rows = Read(gdb, join);
                _tables.Add(cacheKey, rows);
            }

            return rows;
        }
    }

    /// <summary>The text a key value is matched by: trimmed text, integers and reals invariant; <c>null</c> when absent or blank.</summary>
    public static string? KeyText(object? value)
    {
        var text = value switch
        {
            null => null,
            string s => s,
            long number => number.ToString(CultureInfo.InvariantCulture),
            double number => number.ToString("R", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
        var trimmed = text?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> Read(GdbDataSource gdb, TableJoin join)
    {
        using var table = gdb.FindLayer(join.Table);
        if (table is null)
            return NoRows;

        using var definition = table.GetLayerDefn();
        var keyIndex = OgrAttributeValues.FieldIndex(definition, join.KeyField);
        if (keyIndex < 0)
            return NoRows;

        var fieldIndexes = join.Fields.Select(field => OgrAttributeValues.FieldIndex(definition, field)).ToArray();
        var rows = new Dictionary<string, IReadOnlyDictionary<string, object?>>(StringComparer.Ordinal);
        table.ResetReading();
        Feature? next;
        while ((next = table.GetNextFeature()) is not null)
        {
            using var feature = next;
            if (KeyText(OgrAttributeValues.Read(feature, keyIndex)) is not { } key || rows.ContainsKey(key))
                continue;

            var values = new Dictionary<string, object?>(join.Fields.Count, StringComparer.Ordinal);
            for (var i = 0; i < join.Fields.Count; i++)
                values[join.Fields[i]] = fieldIndexes[i] < 0 ? null : OgrAttributeValues.Read(feature, fieldIndexes[i]);
            rows.Add(key, values);
        }

        table.ResetReading();
        return rows;
    }
}
