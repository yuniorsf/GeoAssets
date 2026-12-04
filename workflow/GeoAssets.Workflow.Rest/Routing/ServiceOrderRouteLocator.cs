using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using GeoAssets.Workflow.Orders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GeoAssets.Workflow.Rest.Routing;

/// <summary>
/// Which workflow API root serves an order the client knows only by id (XD01-384): the root it was last read from
/// (<see cref="Remember"/> — every list and read through <see cref="DescriptorRoutedServiceOrderRepository"/> records it),
/// otherwise the first root, in <see cref="IOrderApiRoutes.GetRootsAsync"/> order (the kernel's first), whose host returns the
/// order. An order no root returns — unknown, or outside the caller's organization: the hosts answer both 404 — is placed on
/// <see cref="IOrderApiRoutes.DefaultRoot"/>, whose host then answers the operation exactly as it did before the extraction.
/// A root that fails while probing (its host down, its 401 or 5xx) is logged at Warning and passed over, so an order a
/// healthy root returns is still found (XD01-578); when no root returns the order and one failed, the first failure
/// propagates — the order may be that root's. The memory holds at most <see cref="MaxRemembered"/> orders.
/// </summary>
public sealed partial class ServiceOrderRouteLocator(
    IOrderApiRoutes routes, ClientsByRoot<RestServiceOrderRepository> repositories, ILogger<ServiceOrderRouteLocator>? logger = null)
{
    /// <summary>The most order ids remembered at once; the memory starts over when it is full.</summary>
    public const int MaxRemembered = 10_000;

    private readonly ConcurrentDictionary<string, Uri> _roots = new(StringComparer.Ordinal);

    public void Remember(string orderId, Uri root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);
        ArgumentNullException.ThrowIfNull(root);

        if (_roots.Count >= MaxRemembered && !_roots.ContainsKey(orderId)) _roots.Clear();
        _roots[orderId] = root;
    }

    public void Forget(string orderId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);
        _roots.TryRemove(orderId, out _);
    }

    /// <summary>The root serving <paramref name="orderId"/>.</summary>
    public async Task<Uri> LocateAsync(string orderId, CancellationToken ct) =>
        (await FindAsync(orderId, ct).ConfigureAwait(false)).Root;

    /// <summary>
    /// The root serving <paramref name="orderId"/> and, when finding it meant reading the order, the order as read (null
    /// otherwise, and for an order no root returns).
    /// </summary>
    public async Task<(Uri Root, IServiceOrder? Order)> FindAsync(string orderId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);

        if (_roots.TryGetValue(orderId, out var known)) return (known, null);

        var roots = await routes.GetRootsAsync(ct).ConfigureAwait(false);
        if (roots.Count == 1) return (roots[0], null);

        ExceptionDispatchInfo? firstFailure = null;
        foreach (var root in roots)
        {
            IServiceOrder? order;
            try
            {
                order = await repositories.For(root).GetByIdAsync(orderId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                LogProbeFailed(logger ?? NullLogger<ServiceOrderRouteLocator>.Instance, routes.SourceNameOf(root), root, ex);
                firstFailure ??= ExceptionDispatchInfo.Capture(ex);
                continue;
            }

            if (order is null) continue;

            Remember(orderId, root);
            return (root, order);
        }

        firstFailure?.Throw();
        return (routes.DefaultRoot, null);
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The workflow source {Source} ({Root}) failed while locating an order; the other sources are asked.")]
    private static partial void LogProbeFailed(ILogger logger, string source, Uri root, Exception ex);
}
