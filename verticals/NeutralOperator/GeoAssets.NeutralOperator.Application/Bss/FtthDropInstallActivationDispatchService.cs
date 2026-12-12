using GeoAssets.FieldService.FieldWork;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.NeutralOperator.Application.Bss;

/// <summary>
/// Moves a FTTH drop-install order through <see cref="FtthDropInstallWorkflowGraph"/> via
/// <see cref="FtthDropInstallTransitioner"/>, and — when the destination is
/// <see cref="FtthDropInstallStatus.Activated"/> — notifies the BSS/OSS provider that spawned it
/// (XD01-280's AC2), resolved from the order's own <see cref="BssOrderAttributes.ProviderIdKey"/>
/// rather than a separate tracking table.
/// </summary>
public sealed class FtthDropInstallActivationDispatchService(
    IServiceOrderRepository serviceOrders,
    BssOssOrderAdapterRegistry adapterRegistry,
    IBssOssOutboundWebhookDispatcher outboundDispatcher,
    TimeProvider timeProvider)
{
    public async Task<FtthDropInstallTransitionResult> TransitionAsync(
        string orderId, string newStatus, OrderType ftthOrderType, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(orderId);
        ArgumentException.ThrowIfNullOrEmpty(newStatus);
        ArgumentNullException.ThrowIfNull(ftthOrderType);

        var existing = await serviceOrders.GetByIdAsync(orderId, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"ServiceOrder '{orderId}' not found.");

        if (existing is not ServiceOrder concreteOrder)
            throw new InvalidOperationException($"Expected a {nameof(ServiceOrder)} instance, got {existing.GetType().Name}.");

        FtthDropInstallTransitioner.Transition(concreteOrder, newStatus, timeProvider, ftthOrderType);
        await serviceOrders.UpdateAsync(concreteOrder, ct).ConfigureAwait(false);

        if (!string.Equals(newStatus, FtthDropInstallStatus.Activated, StringComparison.Ordinal))
            return new FtthDropInstallTransitionResult(concreteOrder, ActivationWebhookDispatched: false, ActivationWebhookFailureReason: null);

        return await DispatchActivationAsync(concreteOrder, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Notifies the spawning BSS/OSS provider that <paramref name="order"/> — already saved as
    /// <see cref="FtthDropInstallStatus.Activated"/> — was activated; nothing when it names no provider with an adapter.
    /// Used on its own by the FieldService transition route since XD01-653, which saves the transition itself (with the
    /// caller's attributes, RowVersion and action log) before calling this.
    /// </summary>
    public async Task<FtthDropInstallTransitionResult> DispatchActivationAsync(ServiceOrder order, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(order);

        var providerId = order.Attributes.GetValueOrDefault(BssOrderAttributes.ProviderIdKey);
        if (string.IsNullOrEmpty(providerId) || !adapterRegistry.TryResolve(providerId, out var adapter))
            return new FtthDropInstallTransitionResult(order, ActivationWebhookDispatched: false, ActivationWebhookFailureReason: null);

        try
        {
            var payload = adapter.BuildActivationPayload(order);
            await outboundDispatcher.DispatchAsync(providerId, payload, ct).ConfigureAwait(false);
            return new FtthDropInstallTransitionResult(order, ActivationWebhookDispatched: true, ActivationWebhookFailureReason: null);
        }
        catch (InvalidOperationException ex)
        {
            return new FtthDropInstallTransitionResult(order, ActivationWebhookDispatched: false, ActivationWebhookFailureReason: ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return new FtthDropInstallTransitionResult(order, ActivationWebhookDispatched: false, ActivationWebhookFailureReason: ex.Message);
        }
    }
}
