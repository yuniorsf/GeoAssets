using GeoAssets.Shared.Services.Offline;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>XD01-652: an in-memory <see cref="ILocalEvidenceKeyStore"/>.</summary>
internal sealed class InMemoryEvidenceKeyStore : ILocalEvidenceKeyStore
{
    public Dictionary<string, string> Keys { get; } = new(StringComparer.Ordinal);

    public Task<string?> GetAsync(string serviceOrderId, CancellationToken ct = default) => Task.FromResult(Keys.GetValueOrDefault(serviceOrderId));

    public Task SaveAsync(string serviceOrderId, string key, CancellationToken ct = default)
    {
        Keys[serviceOrderId] = key;
        return Task.CompletedTask;
    }
}
