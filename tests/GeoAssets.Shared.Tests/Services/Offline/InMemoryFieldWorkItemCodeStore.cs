using GeoAssets.FieldService.Contractors;
using GeoAssets.Shared.Services.Offline;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>XD01-674: an in-memory <see cref="ILocalFieldWorkItemCodeStore"/>.</summary>
internal sealed class InMemoryFieldWorkItemCodeStore : ILocalFieldWorkItemCodeStore
{
    public Dictionary<string, LocalFieldWorkItemCodes> Codes { get; } = new(StringComparer.Ordinal);

    public Task<LocalFieldWorkItemCodes?> GetAsync(string serviceOrderId, CancellationToken ct = default) =>
        Task.FromResult(Codes.GetValueOrDefault(serviceOrderId));

    public Task SaveAsync(string serviceOrderId, IReadOnlyList<UsCatalogItemCode> codes, DateTime fetchedAtUtc, CancellationToken ct = default)
    {
        Codes[serviceOrderId] = new LocalFieldWorkItemCodes(codes, fetchedAtUtc);
        return Task.CompletedTask;
    }
}
