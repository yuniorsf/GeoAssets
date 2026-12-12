namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>XD01-650: the outcome of <see cref="IFieldWorkDispatchClient.DispatchAsync"/> — the order's new state on success, else the refusal.</summary>
public sealed record FieldWorkDispatchOutcome(FieldWorkDispatchResult Result, string? Status = null, byte[]? RowVersion = null, string? Message = null);
