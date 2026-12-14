using GeoAssets.IpBilling.Calculation;

namespace GeoAssets.IpBilling.Recalculation;

/// <summary>The kWh entries of a validated Fiscalização or Ofício order's stored lines (XD01-320).</summary>
public interface IInspectionLineSource
{
    /// <summary>
    /// The order's stored lines as <see cref="InspectionPointEntry"/>s, or <c>null</c> when it is
    /// neither a Fiscalização nor an Ofício.
    /// </summary>
    /// <exception cref="InvalidOperationException">A stored line is inconsistent (lamp detail
    /// claims more points than its group counts).</exception>
    Task<IReadOnlyList<InspectionPointEntry>?> GetEntriesAsync(string serviceOrderId, CancellationToken ct = default);
}
