using GeoAssets.FieldService.Contractors;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>XD01-645: a US catalog write's outcome — the stored version, or the refusal.</summary>
public sealed record UsCatalogWriteOutcome(UsCatalogWriteResult Result, UsCatalogEntry? Entry = null, string? Message = null);
