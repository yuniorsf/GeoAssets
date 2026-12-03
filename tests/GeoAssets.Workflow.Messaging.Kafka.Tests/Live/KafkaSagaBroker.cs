using GeoAssets.Workflow.Messaging.Testing;

namespace GeoAssets.Workflow.Messaging.Kafka.Tests.Live;

/// <summary>
/// The approval saga's channel on the live Kafka broker (XD01-527): one topic per scenario — the one topic every host
/// publishes its integration events to and reads them from, as deployed (<c>WorkflowKafka:TopicName</c> =
/// <c>WorkflowKafkaConsumer:TopicName</c>) — each host in a consumer group of its own (its consumers then join
/// <c>{GroupId}.{ConsumerKey}</c>). <see cref="DeleteTopicsAsync"/> deletes the topics it created.
/// </summary>
internal sealed class KafkaSagaBroker : ISagaBroker
{
    private readonly List<string> _topics = [];

    public async Task<SagaBrokerChannel> OpenChannelAsync(string scenario)
    {
        var topic = await KafkaBroker.CreateTopicAsync($"saga-{scenario}", partitions: 2);
        _topics.Add(topic);
        var bootstrap = await KafkaBroker.BootstrapServersAsync();
        return new SagaBrokerChannel(
            Settings(bootstrap, topic, $"kernel-{Guid.NewGuid():N}"),
            Settings(bootstrap, topic, $"neutral-operator-{Guid.NewGuid():N}"));
    }

    /// <summary>A host's Kafka transport on <paramref name="topic"/>, in consumer group <paramref name="groupId"/>.</summary>
    public static Dictionary<string, string?> Settings(string bootstrap, string topic, string groupId)
    {
        var settings = SagaScenario.BaseSettings();
        settings["Workflow:Outbox:Transport"] = "Kafka";
        settings["WorkflowKafka:BootstrapServers"] = bootstrap;
        settings["WorkflowKafka:TopicName"] = topic;
        settings["WorkflowKafkaConsumer:BootstrapServers"] = bootstrap;
        settings["WorkflowKafkaConsumer:TopicName"] = topic;
        settings["WorkflowKafkaConsumer:GroupId"] = groupId;
        return settings;
    }

    public Task DeleteTopicsAsync() => KafkaBroker.DeleteTopicsAsync([.. _topics]);
}
