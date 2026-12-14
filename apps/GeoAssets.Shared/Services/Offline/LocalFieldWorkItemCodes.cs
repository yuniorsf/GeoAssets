using GeoAssets.FieldService.Contractors;

namespace GeoAssets.Shared.Services.Offline;

/// <summary>XD01-674: a field-work order's catalog item codes as the device last fetched them, and when.</summary>
public sealed record LocalFieldWorkItemCodes(IReadOnlyList<UsCatalogItemCode> Codes, DateTime FetchedAtUtc);
