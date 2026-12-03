using GeoAssets.Core.Messaging;

namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>The handler a live consumer resolves per message (scoped), writing to the singleton <see cref="DeliveryLog{TEvent}"/>.</summary>
public sealed class LoggingHandler<TEvent>(DeliveryLog<TEvent> log) : IIntegrationEventHandler<TEvent>
    where TEvent : notnull
{
    public Task HandleAsync(TEvent message, IntegrationMessageContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(context);
        return log.RecordAsync(message, context);
    }
}
