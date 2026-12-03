namespace GeoAssets.Ingestion.Tests.Fakes;

internal sealed record GdbRow(string? Wkt, IReadOnlyDictionary<string, object?> Values)
{
    public static GdbRow At(string? wkt, params (string Name, object? Value)[] values)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            map[name] = value;
        }

        return new GdbRow(wkt, map);
    }
}
