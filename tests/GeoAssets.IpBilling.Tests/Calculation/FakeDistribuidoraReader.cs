using GeoAssets.Core.Models;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Repositories;

namespace GeoAssets.IpBilling.Tests.Calculation;

/// <summary>An in-memory <see cref="IDistribuidoraReader"/>.</summary>
internal sealed class FakeDistribuidoraReader : IDistribuidoraReader
{
    private readonly Dictionary<Guid, Distribuidora> _items = [];

    public FakeDistribuidoraReader With(Distribuidora distribuidora)
    {
        _items[distribuidora.Id] = distribuidora;
        return this;
    }

    public Task<Distribuidora?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_items.GetValueOrDefault(id));

    public Task<PagedResult<Distribuidora>> GetPageAsync(int page, int pageSize, CancellationToken ct = default) =>
        Task.FromResult(new PagedResult<Distribuidora>
        {
            Items = _items.Values.OrderBy(d => d.Name, StringComparer.Ordinal).Skip((page - 1) * pageSize).Take(pageSize).ToList(),
            TotalCount = _items.Count,
        });
}
