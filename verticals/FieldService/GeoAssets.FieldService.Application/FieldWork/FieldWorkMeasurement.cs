namespace GeoAssets.FieldService.FieldWork;

/// <summary>
/// XD01-651: one measurement a technician takes on a field-work order — <paramref name="Key"/> (e.g.
/// <c>groundResistance</c>), <paramref name="Value"/> in <paramref name="Unit"/>, taken at <paramref name="TakenAtUtc"/>.
/// Kept on the order in the <see cref="FieldWorkMeasurements.AttributeKey"/> attribute.
/// </summary>
public sealed record FieldWorkMeasurement(string Key, double Value, string Unit, DateTime TakenAtUtc);
