namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>XD01-645: <see cref="IFieldWorkInspectionClient.InspectAsync"/>'s outcome — what was posted, or the refusal.</summary>
public sealed record FieldWorkInspectionOutcome(
    FieldWorkInspectionResult Result, decimal TotalUs = 0, decimal TotalBrl = 0, int PostingCount = 0, string? Message = null);
