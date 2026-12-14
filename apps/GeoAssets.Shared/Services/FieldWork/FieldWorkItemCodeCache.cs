using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-674: the US catalog item codes of the device's open field-work orders — what the BoQ picker of the execution page
/// offers, offline too. Sync refreshes them while online (<see cref="RefreshAsync"/>): an open order whose codes the device
/// lacks, holds none of (its catalog was empty when fetched), or fetched more than <see cref="MaxAge"/> ago, gets them from the
/// server, at most <see cref="MaxFetchesPerRefresh"/> orders per sync and <see cref="MaxCodesPerOrder"/> codes per order. The
/// server still checks every recorded code.
/// </summary>
public sealed class FieldWorkItemCodeCache(ILocalFieldWorkItemCodeStore store, IFieldWorkItemCodeClient client, TimeProvider timeProvider)
{
    /// <summary>The most orders one refresh fetches codes for; the rest come with the next sync.</summary>
    public const int MaxFetchesPerRefresh = 20;

    /// <summary>The codes asked for per request (the route's maximum).</summary>
    public const int PageSize = 100;

    /// <summary>The most codes kept per order.</summary>
    public const int MaxCodesPerOrder = 1000;

    /// <summary>How long fetched codes are kept before a sync fetches them again.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(12);

    private static readonly HashSet<string> ClosedStatuses = new(StringComparer.Ordinal)
    {
        FieldWorkStatus.Completed, FieldWorkStatus.Inspected, FieldWorkStatus.Cancelled,
    };

    /// <summary>The order's codes the device holds; fetched now when it holds none and the server can be reached, else none.</summary>
    public async Task<IReadOnlyList<UsCatalogItemCode>> GetAsync(string serviceOrderId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(serviceOrderId);
        if (await store.GetAsync(serviceOrderId, ct).ConfigureAwait(false) is { Codes.Count: > 0 } cached)
            return cached.Codes;

        try
        {
            return await FetchAsync(serviceOrderId, ct).ConfigureAwait(false) ?? [];
        }
        catch (Exception ex) when (IsUnreachable(ex, ct))
        {
            return [];
        }
    }

    /// <summary>
    /// Fetches the codes of the open field-work orders among <paramref name="orders"/> that the device lacks or holds stale,
    /// and answers for how many orders it stored them. A network failure ends the refresh quietly.
    /// </summary>
    public async Task<int> RefreshAsync(IEnumerable<ServiceOrder> orders, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(orders);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var stored = 0;
        var fetched = 0;
        foreach (var order in orders.Where(IsOpenFieldWork))
        {
            if (fetched == MaxFetchesPerRefresh) break;
            if (await store.GetAsync(order.Id, ct).ConfigureAwait(false) is { Codes.Count: > 0 } cached && now - cached.FetchedAtUtc < MaxAge)
                continue;

            fetched++;
            try
            {
                if (await FetchAsync(order.Id, ct).ConfigureAwait(false) is not null)
                    stored++;
            }
            catch (Exception ex) when (IsUnreachable(ex, ct))
            {
                break;
            }
        }

        return stored;
    }

    /// <summary>Fetches and stores the order's codes; null (and the earlier copy kept) when the server answers none.</summary>
    private async Task<IReadOnlyList<UsCatalogItemCode>?> FetchAsync(string serviceOrderId, CancellationToken ct)
    {
        var codes = new List<UsCatalogItemCode>();
        for (var page = 1; codes.Count < MaxCodesPerOrder; page++)
        {
            var answer = await client.GetPageAsync(serviceOrderId, page, PageSize, ct).ConfigureAwait(false);
            if (answer is null)
                return null;

            codes.AddRange(answer.Items);
            if (answer.Items.Count < PageSize || codes.Count >= answer.TotalCount)
                break;
        }

        await store.SaveAsync(serviceOrderId, codes, timeProvider.GetUtcNow().UtcDateTime, ct).ConfigureAwait(false);
        return codes;
    }

    private static bool IsUnreachable(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    private static bool IsOpenFieldWork(ServiceOrder order) =>
        FieldWorkRoutes.IsFieldWorkOrderType(order.OrderTypeId) && !ClosedStatuses.Contains(order.Status);
}
