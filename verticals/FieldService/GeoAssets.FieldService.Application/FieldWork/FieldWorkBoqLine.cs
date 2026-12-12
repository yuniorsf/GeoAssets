namespace GeoAssets.FieldService.FieldWork;

/// <summary>XD01-645: one Bill-of-Quantities line of a field-work order — a US catalog item code and its quantity.</summary>
public sealed record FieldWorkBoqLine(string ItemCode, decimal Quantity);
