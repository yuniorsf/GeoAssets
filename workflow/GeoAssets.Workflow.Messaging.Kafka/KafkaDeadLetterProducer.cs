using Confluent.Kafka;

namespace GeoAssets.Workflow.Messaging.Kafka;

/// <summary>
/// The dead-letter producer of one <see cref="KafkaIntegrationEventConsumer{TEvent}"/> (XD01-541), built on its first dead
/// letter — a consumer whose messages never fail opens no producer connection.
/// </summary>
internal sealed class KafkaDeadLetterProducer : IDisposable
{
    private readonly ProducerConfig _config;
    private IProducer<string?, byte[]>? _producer;

    public KafkaDeadLetterProducer(ProducerConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
    }

    /// <summary>Publishes <paramref name="message"/> to <paramref name="topic"/> and waits for the broker's acknowledgement.</summary>
    public Task PublishAsync(string topic, Message<string?, byte[]> message, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        ArgumentNullException.ThrowIfNull(message);

        _producer ??= new ProducerBuilder<string?, byte[]>(_config).Build();
        return _producer.ProduceAsync(topic, message, ct);
    }

    public void Dispose()
    {
        if (_producer is null) return;
        _producer.Flush(TimeSpan.FromSeconds(5));
        _producer.Dispose();
        _producer = null;
    }
}
