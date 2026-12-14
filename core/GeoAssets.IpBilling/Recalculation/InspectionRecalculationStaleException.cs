namespace GeoAssets.IpBilling.Recalculation;

/// <summary>
/// Apply's recomputed results differ from the previewed ones (XD01-320): a chart row, a
/// Município link or a posting changed after the preview. Nothing was applied;
/// <see cref="Current"/> is the preview as it stands now.
/// </summary>
public sealed class InspectionRecalculationStaleException : InvalidOperationException
{
    public InspectionRecalculationStaleException(InspectionRecalculationPreview current)
        : base("The recalculation changed since it was previewed; preview it again.")
    {
        Current = current;
    }

    public InspectionRecalculationStaleException() => Current = null;

    public InspectionRecalculationStaleException(string message) : base(message) => Current = null;

    public InspectionRecalculationStaleException(string message, Exception innerException)
        : base(message, innerException) => Current = null;

    public InspectionRecalculationPreview? Current { get; }
}
