using OSGeo.OGR;

namespace GeoAssets.Ingestion.FileGeodatabase;

/// <summary>
/// XD01-455: reads an OGR field as the raw value a profile mapper expects: integers as <see cref="long"/>, reals as
/// <see cref="double"/>, dates as <see cref="DateTime"/> (unspecified kind), anything else as text; unset or null
/// fields as <c>null</c>.
/// </summary>
internal static class OgrAttributeValues
{
    public static object? Read(Feature feature, int index)
    {
        ArgumentNullException.ThrowIfNull(feature);
        if (!feature.IsFieldSetAndNotNull(index))
            return null;

        return feature.GetFieldType(index) switch
        {
            FieldType.OFTInteger or FieldType.OFTInteger64 => feature.GetFieldAsInteger64(index),
            FieldType.OFTReal => feature.GetFieldAsDouble(index),
            FieldType.OFTDate or FieldType.OFTDateTime => ReadDate(feature, index),
            _ => feature.GetFieldAsString(index),
        };
    }

    /// <summary>The index of the field <paramref name="name"/> in <paramref name="definition"/> (ignoring case), else -1.</summary>
    public static int FieldIndex(FeatureDefn definition, string name)
    {
        ArgumentNullException.ThrowIfNull(definition);
        for (var i = 0; i < definition.GetFieldCount(); i++)
        {
            using var field = definition.GetFieldDefn(i);
            if (string.Equals(field.GetName(), name, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return -1;
    }

    private static object ReadDate(Feature feature, int index)
    {
        feature.GetFieldAsDateTime(index, out var year, out var month, out var day, out var hour, out var minute, out var second, out _);
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)
            || hour is < 0 or > 23 || minute is < 0 or > 59 || second is < 0 or >= 60)
        {
            return feature.GetFieldAsString(index);
        }

        return new DateTime(year, month, day, hour, minute, (int)second, DateTimeKind.Unspecified);
    }
}
