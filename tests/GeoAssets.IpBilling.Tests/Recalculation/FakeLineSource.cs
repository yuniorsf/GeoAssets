using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Recalculation;

namespace GeoAssets.IpBilling.Tests.Recalculation;

/// <summary>Stored lines by order id; an order mapped to <c>null</c> entries throws like inconsistent lines.</summary>
internal sealed class FakeLineSource : IInspectionLineSource
{
    public Dictionary<string, IReadOnlyList<InspectionPointEntry>?> Entries { get; } = new(StringComparer.Ordinal);

    public Task<IReadOnlyList<InspectionPointEntry>?> GetEntriesAsync(string serviceOrderId, CancellationToken ct = default)
    {
        if (!Entries.TryGetValue(serviceOrderId, out var entries))
        {
            return Task.FromResult<IReadOnlyList<InspectionPointEntry>?>(null);
        }

        return entries is null
            ? throw new InvalidOperationException($"Lines of '{serviceOrderId}' are inconsistent.")
            : Task.FromResult<IReadOnlyList<InspectionPointEntry>?>(entries);
    }
}
