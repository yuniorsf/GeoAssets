using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Fiscalizacao;
using GeoAssets.IpBilling.Oficio;

namespace GeoAssets.IpBilling.Recalculation;

/// <summary>
/// Default <see cref="IInspectionLineSource"/>: a Fiscalização header first, then an Ofício
/// header, mapped by <see cref="FiscalizacaoKwhEntryMapper"/>/<see cref="OficioKwhEntryMapper"/>
/// exactly as validation maps them.
/// </summary>
public sealed class InspectionLineSource(
    IFiscalizacaoRepository fiscalizacaoRepository,
    IOficioRepository oficioRepository) : IInspectionLineSource
{
    public async Task<IReadOnlyList<InspectionPointEntry>?> GetEntriesAsync(
        string serviceOrderId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceOrderId);

        if (await fiscalizacaoRepository.GetHeaderAsync(serviceOrderId, ct).ConfigureAwait(false) is not null)
        {
            var lines = await fiscalizacaoRepository.GetLinesAsync(serviceOrderId, ct).ConfigureAwait(false);
            return FiscalizacaoKwhEntryMapper.ToEntries(lines);
        }

        if (await oficioRepository.GetHeaderAsync(serviceOrderId, ct).ConfigureAwait(false) is not null)
        {
            var lines = await oficioRepository.GetLinesAsync(serviceOrderId, ct).ConfigureAwait(false);
            return OficioKwhEntryMapper.ToEntries(lines);
        }

        return null;
    }
}
