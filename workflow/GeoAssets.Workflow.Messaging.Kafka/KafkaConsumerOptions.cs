namespace GeoAssets.Workflow.Messaging.Kafka;

/// <summary>
/// Configuration options for <see cref="KafkaIntegrationEventConsumer{TEvent}"/>.
/// </summary>
public sealed class KafkaConsumerOptions
{
    public const string SectionName = "WorkflowKafkaConsumer";

    /// <summary>
    /// The sub-section of <see cref="SectionName"/> holding one named consumer's overrides (XD01-383):
    /// <c>WorkflowKafkaConsumer:Consumers:{key}</c> — e.g. its own <see cref="GroupId"/> — over the shared settings.
    /// </summary>
    public const string ConsumersSectionName = "Consumers";

    /// <summary>The suffix of the default <see cref="DeadLetterTopicName"/>.</summary>
    public const string DeadLetterTopicSuffix = ".dlq";

    public string BootstrapServers { get; set; } = "localhost:9092";

    public string TopicName { get; set; } = string.Empty;

    public string GroupId { get; set; } = "geoassets-consumer";

    public string ConsumerName { get; set; } = "default-kafka-consumer";

    public string? TargetCatalogInstanceId { get; set; }

    public TimeSpan IdlePollInterval { get; set; } = TimeSpan.FromMilliseconds(100);

    public TimeSpan InboxRetentionPeriod { get; set; } = TimeSpan.FromDays(7);

    public Dictionary<string, string> AdditionalConfig { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The message types this consumer handles (ordinal, XD01-383); empty — the default — handles the one type its payload is
    /// published under (<c>IntegrationEventPayloadTypes</c>, XD01-611; a payload published under several types, or none, must
    /// name them here). A message of another type on the topic is skipped (its offset committed, nothing handled), so several
    /// consumers can share one topic, each in its own group.
    /// </summary>
    public IList<string> MessageTypes { get; } = [];

    /// <summary>
    /// How many times a message whose handler throws is delivered before it is dead-lettered (XD01-541; at least 1, default
    /// 5). A failed delivery pauses its partition and re-reads the same offset after <see cref="RetryBackoff"/>, doubled on
    /// each further failure up to <see cref="MaxRetryBackoff"/>; the partition's offset is never committed past it. The count
    /// lives in the consumer's memory: a restart or a rebalance starts it again from the committed offset.
    /// </summary>
    public int MaxDeliveryAttempts { get; set; } = 5;

    /// <summary>The pause before the first redelivery of a failed message (XD01-541; default 1 s, doubled per further failure).</summary>
    public TimeSpan RetryBackoff { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest pause between two deliveries of a failed message (XD01-541; default 30 s).</summary>
    public TimeSpan MaxRetryBackoff { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The topic a message is published to once its <see cref="MaxDeliveryAttempts"/> are spent (XD01-541); blank — the
    /// default — is <c>{TopicName}.dlq</c> (<see cref="DeadLetterTopicSuffix"/>). It must exist: it is not created here, and
    /// while it can't be written the message stays on its partition (retried after <see cref="MaxRetryBackoff"/>) instead of
    /// being committed. The dead letter keeps the original key, value, timestamp and headers, plus the <c>dlq-*</c> headers of
    /// <see cref="KafkaDeadLetterHeaders"/>. Its producer uses <see cref="BootstrapServers"/> and <see cref="AdditionalConfig"/>.
    /// </summary>
    public string? DeadLetterTopicName { get; set; }

    /// <summary>The dead-letter topic: <see cref="DeadLetterTopicName"/>, else <c>{TopicName}.dlq</c>.</summary>
    public string ResolveDeadLetterTopicName() =>
        string.IsNullOrWhiteSpace(DeadLetterTopicName) ? TopicName + DeadLetterTopicSuffix : DeadLetterTopicName;
}
