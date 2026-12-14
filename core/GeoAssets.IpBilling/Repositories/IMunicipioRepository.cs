using GeoAssets.IpBilling.Models;

namespace GeoAssets.IpBilling.Repositories;

/// <summary>
/// Persistence abstraction for <see cref="Municipio"/> — admin-managed reference data
/// (XD01-177 adds the REST API and grant-provisioning wiring on top of this).
/// </summary>
public interface IMunicipioRepository
{
    Task<Municipio?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<Municipio?> GetByIbgeCodeAsync(string ibgeCode, CancellationToken ct = default);

    Task<IReadOnlyList<Municipio>> GetAllAsync(CancellationToken ct = default);

    /// <summary>
    /// The municípios of <paramref name="ids"/> in one batch read (XD01-683), so a response naming several never reads them
    /// one by one; an unknown id is absent, a repeated one read once. This default reads one per distinct id — a store
    /// that can read them together overrides it.
    /// </summary>
    async Task<IReadOnlyList<Municipio>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var found = new List<Municipio>(ids.Count);
        foreach (var id in ids.Distinct())
        {
            if (await GetByIdAsync(id, ct).ConfigureAwait(false) is { } municipio)
                found.Add(municipio);
        }

        return found;
    }

    Task AddAsync(Municipio municipio, CancellationToken ct = default);

    Task UpdateAsync(Municipio municipio, CancellationToken ct = default);

    Task DeleteAsync(Guid id, CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}
