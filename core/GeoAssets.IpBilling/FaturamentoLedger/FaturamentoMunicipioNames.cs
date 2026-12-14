using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Repositories;

namespace GeoAssets.IpBilling.FaturamentoLedger;

/// <summary>
/// Fills the município display fields of the Faturamento ledger's responses (XD01-683):
/// <see cref="Faturamento.MunicipioName"/>/<see cref="Faturamento.MunicipioUf"/> and their
/// <see cref="FaturamentoBatchSkip"/> counterparts, every município of one response read in one
/// <see cref="IMunicipioRepository.GetByIdsAsync"/> — none when there is nothing to name.
/// </summary>
public static class FaturamentoMunicipioNames
{
    /// <summary>The municípios of <paramref name="municipioIds"/> by id, read in one batch; empty without a read when there are none.</summary>
    public static async Task<IReadOnlyDictionary<Guid, Municipio>> ReadAsync(
        IMunicipioRepository municipios, IEnumerable<Guid> municipioIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(municipios);
        ArgumentNullException.ThrowIfNull(municipioIds);

        var ids = municipioIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, Municipio>();

        var found = await municipios.GetByIdsAsync(ids, ct).ConfigureAwait(false);
        var byId = new Dictionary<Guid, Municipio>(found.Count);
        foreach (var municipio in found)
            byId.TryAdd(municipio.Id, municipio);

        return byId;
    }

    /// <summary>Sets the município fields of every one of <paramref name="faturamentos"/>, read in one batch.</summary>
    public static async Task HydrateAsync(
        IReadOnlyCollection<Faturamento> faturamentos, IMunicipioRepository municipios, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(faturamentos);

        var byId = await ReadAsync(municipios, faturamentos.Select(f => f.MunicipioId), ct).ConfigureAwait(false);
        Apply(faturamentos, byId);
    }

    /// <summary>Sets the município fields of <paramref name="faturamentos"/> from <paramref name="municipios"/>.</summary>
    public static void Apply(IEnumerable<Faturamento> faturamentos, IReadOnlyDictionary<Guid, Municipio> municipios)
    {
        ArgumentNullException.ThrowIfNull(faturamentos);
        ArgumentNullException.ThrowIfNull(municipios);

        foreach (var faturamento in faturamentos)
        {
            if (!municipios.TryGetValue(faturamento.MunicipioId, out var municipio)) continue;

            faturamento.MunicipioName = NullIfBlank(municipio.Name);
            faturamento.MunicipioUf = NullIfBlank(municipio.Uf);
        }
    }

    /// <summary><paramref name="skip"/> with its município's fields from <paramref name="municipios"/>; unchanged when it is not there.</summary>
    public static FaturamentoBatchSkip Named(FaturamentoBatchSkip skip, IReadOnlyDictionary<Guid, Municipio> municipios)
    {
        ArgumentNullException.ThrowIfNull(skip);
        ArgumentNullException.ThrowIfNull(municipios);

        return municipios.TryGetValue(skip.MunicipioId, out var municipio)
            ? skip with { MunicipioName = NullIfBlank(municipio.Name), MunicipioUf = NullIfBlank(municipio.Uf) }
            : skip;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
