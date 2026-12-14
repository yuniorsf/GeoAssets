using GeoAssets.IpBilling.Levantamento;
using GeoAssets.IpBilling.Repositories;

namespace GeoAssets.IpBilling.Recalculation;

/// <summary>Default <see cref="IInspectionChartSources"/> over the registered repositories.</summary>
public sealed class InspectionChartSources(
    IDistribuidoraLampWattageReader distribuidoraChart,
    ILampTypeRepository standardChart,
    ILevantamentoRepository levantamentos) : IInspectionChartSources
{
    public IDistribuidoraLampWattageReader DistribuidoraChart { get; } = distribuidoraChart;

    public ILampTypeRepository StandardChart { get; } = standardChart;

    public ILevantamentoRepository Levantamentos { get; } = levantamentos;
}
