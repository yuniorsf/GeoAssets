using System.Diagnostics;
using System.Diagnostics.Metrics;
using GeoAssets.Infrastructure.Observability;

namespace GeoAssets.Workflow.Messaging.Kafka;

/// <summary>
/// The Kafka consumer's failure instruments (XD01-541), created on the <see cref="GeoAssetsMeter.MeterName"/> meter through
/// <see cref="IMeterFactory"/> so the host's OpenTelemetry pipeline exports them with the other domain metrics:
/// <c>geoassets.messaging.kafka.redeliveries</c> (a failed delivery scheduled again) and
/// <c>geoassets.messaging.kafka.dead_letters</c> (a message whose attempts are spent, tag <c>outcome</c> =
/// <see cref="Published"/>|<see cref="Failed"/>). Low-cardinality tags only — <c>messaging.destination.name</c> (the
/// consumed topic), <c>messaging.consumer.group.name</c> and <c>error.type</c> (the exception's type) — never a message,
/// order, batch or organization id; those are on the log line and the consume span.
/// </summary>
internal sealed class KafkaConsumerMetrics
{
    public const string RedeliveriesName = "geoassets.messaging.kafka.redeliveries";

    public const string DeadLettersName = "geoassets.messaging.kafka.dead_letters";

    public const string Published = "published";

    public const string Failed = "failed";

    /// <summary>The factory's meter: the factory owns and disposes it with the container.</summary>
    private readonly Meter _meter;

    private readonly Counter<long> _redeliveries;

    private readonly Counter<long> _deadLetters;

    public KafkaConsumerMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        _meter = meterFactory.Create(GeoAssetsMeter.MeterName);
        _redeliveries = _meter.CreateCounter<long>(
            RedeliveriesName,
            unit: "{messages}",
            description: "Kafka deliveries whose handler threw, scheduled for redelivery from the same offset (tags: messaging.destination.name, messaging.consumer.group.name, error.type).");
        _deadLetters = _meter.CreateCounter<long>(
            DeadLettersName,
            unit: "{messages}",
            description: "Kafka messages whose delivery attempts were spent, by dead-letter outcome (tags: outcome=published|failed, messaging.destination.name, messaging.consumer.group.name, error.type).");
    }

    public void RecordRedelivery(string topic, string group, Exception exception) =>
        _redeliveries.Add(1, Tags(topic, group, exception));

    public void RecordDeadLetter(string topic, string group, Exception exception, string outcome)
    {
        var tags = Tags(topic, group, exception);
        tags.Add("outcome", outcome);
        _deadLetters.Add(1, tags);
    }

    private static TagList Tags(string topic, string group, Exception exception) => new()
    {
        { "messaging.destination.name", topic },
        { "messaging.consumer.group.name", group },
        { "error.type", exception.GetType().FullName ?? exception.GetType().Name },
    };
}
