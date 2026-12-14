using GeoAssets.IpBilling.Levantamento;
using GeoAssets.IpBilling.Repositories;

namespace GeoAssets.IpBilling.Recalculation;

/// <summary>
/// The reference data a Fiscalização/Ofício conversion reads (XD01-320): the Distribuidora's
/// chart, the global standard chart, and the validated Levantamentos the retroactive window is
/// anchored at.
/// </summary>
public interface IInspectionChartSources
{
    IDistribuidoraLampWattageReader DistribuidoraChart { get; }

    ILampTypeRepository StandardChart { get; }

    ILevantamentoRepository Levantamentos { get; }
}
