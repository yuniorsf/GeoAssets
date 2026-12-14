namespace GeoAssets.IpBilling.Recalculation;

/// <summary>
/// Apply was refused because the recalculation has errors (XD01-320): a posting could not be
/// recomputed, the Distribuidora's chart has no row, or the run is too large. Nothing was applied;
/// <see cref="Preview"/> lists the errors.
/// </summary>
public sealed class InspectionRecalculationBlockedException : InvalidOperationException
{
    public InspectionRecalculationBlockedException(InspectionRecalculationPreview preview)
        : base("The recalculation has errors; fix them and preview it again before applying.")
    {
        Preview = preview;
    }

    public InspectionRecalculationBlockedException() => Preview = null;

    public InspectionRecalculationBlockedException(string message) : base(message) => Preview = null;

    public InspectionRecalculationBlockedException(string message, Exception innerException)
        : base(message, innerException) => Preview = null;

    public InspectionRecalculationPreview? Preview { get; }
}
