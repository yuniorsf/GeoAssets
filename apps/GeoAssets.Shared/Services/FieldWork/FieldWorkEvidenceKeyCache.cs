using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-652: the evidence keys of the device's field-work orders (any <c>field-work</c> type since XD01-654, so the upstream CTO repair orders too; and, XD01-653, its FTTH drop-install orders not yet activated). Sync refreshes them while online
/// (<see cref="RefreshAsync"/>): each open field-work order without a key gets its own from the server, at most
/// <see cref="MaxFetchesPerRefresh"/> per sync. A photo is then signed with <see cref="GetAsync"/> — offline too.
/// </summary>
public sealed class FieldWorkEvidenceKeyCache(ILocalEvidenceKeyStore keys, IFieldWorkPhotoClient client)
{
    /// <summary>The most keys one refresh asks the server for; the rest come with the next sync.</summary>
    public const int MaxFetchesPerRefresh = 50;

    private static readonly HashSet<string> ClosedStatuses = new(StringComparer.Ordinal)
    {
        FieldWorkStatus.Completed, FieldWorkStatus.Inspected, FieldWorkStatus.Cancelled,
    };

    /// <summary>The order's evidence key, if the device holds one.</summary>
    public Task<string?> GetAsync(string serviceOrderId, CancellationToken ct = default) => keys.GetAsync(serviceOrderId, ct);

    /// <summary>
    /// Fetches the keys the device lacks for the open field-work orders among <paramref name="orders"/> and answers how
    /// many it stored. A network failure ends the refresh quietly: the keys come with a later sync.
    /// </summary>
    public async Task<int> RefreshAsync(IEnumerable<ServiceOrder> orders, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(orders);

        var stored = 0;
        var fetched = 0;
        foreach (var order in orders.Where(IsOpenFieldWork))
        {
            if (fetched == MaxFetchesPerRefresh) break;
            if (await keys.GetAsync(order.Id, ct).ConfigureAwait(false) is not null) continue;

            fetched++;
            string? key;
            try
            {
                key = await client.GetEvidenceKeyAsync(order.Id, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                break;
            }

            if (key is null) continue;
            await keys.SaveAsync(order.Id, key, ct).ConfigureAwait(false);
            stored++;
        }

        return stored;
    }

    private static bool IsOpenFieldWork(ServiceOrder order) =>
        (FieldWorkRoutes.IsFieldWorkOrderType(order.OrderTypeId) && !ClosedStatuses.Contains(order.Status))
        || (string.Equals(order.OrderTypeId, FtthDropInstallOrderTypes.FtthDropInstallId, StringComparison.Ordinal)
            && !string.Equals(order.Status, FtthDropInstallStatus.Activated, StringComparison.Ordinal));
}
