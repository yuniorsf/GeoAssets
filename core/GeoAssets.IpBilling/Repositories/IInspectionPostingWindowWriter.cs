using GeoAssets.IpBilling.Calculation;

namespace GeoAssets.IpBilling.Repositories;

/// <summary>
/// Records the <see cref="InspectionRetroactiveWindow"/> on a Fiscalização/Ofício posting
/// (XD01-320), in the same unit of work as the posting itself: the next
/// <see cref="IFaturamentoRepository.SaveChangesAsync"/> stores both.
/// </summary>
public interface IInspectionPostingWindowWriter
{
    /// <summary>
    /// Sets the window on the posting of <paramref name="serviceOrderId"/> for
    /// <paramref name="competencia"/>, including one added but not yet saved. A missing posting is
    /// a no-op.
    /// </summary>
    Task RecordRetroactiveWindowAsync(
        string serviceOrderId, string competencia, InspectionRetroactiveWindow window, CancellationToken ct = default);
}
