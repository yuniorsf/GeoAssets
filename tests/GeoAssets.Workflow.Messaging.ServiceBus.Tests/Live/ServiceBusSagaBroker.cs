using GeoAssets.NeutralOperator.Application.Occupancy.Saga;
using GeoAssets.Server;
using GeoAssets.Workflow.Messaging.Testing;

namespace GeoAssets.Workflow.Messaging.ServiceBus.Tests.Live;

/// <summary>
/// The approval saga's channel on the Service Bus Emulator (XD01-527): the scenario's topic of <c>Live/Config.json</c>
/// (<c>it.saga.{scenario}</c>) — the one topic every host publishes to (<c>WorkflowServiceBus:TopicName</c>) and reads
/// (<c>WorkflowServiceBusConsumer:TopicName</c>), as deployed — and a subscription of its own for each saga consumer
/// (<c>WorkflowServiceBusConsumer:Consumers:{key}:SubscriptionName</c>): the kernel's <c>kernel-apply</c>, the
/// NeutralOperator host's <c>no-applied</c> and <c>no-rejected</c>. The subscriptions have no filter rule: each consumer
/// skips the other types itself.
/// </summary>
internal sealed class ServiceBusSagaBroker : ISagaBroker
{
    public async Task<SagaBrokerChannel> OpenChannelAsync(string scenario)
    {
        var connectionString = await ServiceBusEmulator.ConnectionStringAsync();
        var topic = $"it.saga.{scenario}";
        return new SagaBrokerChannel(
            Settings(connectionString, topic, (AssetMutationBatchApplyHandler.ConsumerKey, "kernel-apply")),
            Settings(
                connectionString,
                topic,
                (OccupancyApplySagaService.AppliedConsumerKey, "no-applied"),
                (OccupancyApplySagaService.RejectedConsumerKey, "no-rejected")));
    }

    /// <summary>A host's Service Bus transport on <paramref name="topic"/>, each consumer key on its subscription.</summary>
    public static Dictionary<string, string?> Settings(string connectionString, string topic, params (string ConsumerKey, string Subscription)[] consumers)
    {
        var settings = SagaScenario.BaseSettings();
        settings["Workflow:Outbox:Transport"] = "ServiceBus";
        settings["WorkflowServiceBus:ConnectionString"] = connectionString;
        settings["WorkflowServiceBus:TopicName"] = topic;
        settings["WorkflowServiceBusConsumer:ConnectionString"] = connectionString;
        settings["WorkflowServiceBusConsumer:TopicName"] = topic;
        foreach (var (consumerKey, subscription) in consumers)
            settings[$"WorkflowServiceBusConsumer:Consumers:{consumerKey}:SubscriptionName"] = subscription;
        return settings;
    }
}
