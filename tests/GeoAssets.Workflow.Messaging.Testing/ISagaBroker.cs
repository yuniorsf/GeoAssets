namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>
/// The live broker a saga scenario runs over: a channel of the scenario's own (a Kafka topic, a Service Bus topic and its
/// subscriptions), and each host's transport settings on it — the configuration keys the hosts read in production
/// (<c>Workflow:Outbox:Transport</c>, <c>WorkflowKafka…</c> / <c>WorkflowServiceBus…</c>).
/// </summary>
public interface ISagaBroker
{
    /// <summary>Prepares the channel named after <paramref name="scenario"/> and returns the hosts' settings on it.</summary>
    Task<SagaBrokerChannel> OpenChannelAsync(string scenario);
}
