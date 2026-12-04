using Confluent.Kafka;
using GeoAssets.Core.Messaging;
using GeoAssets.Infrastructure.Observability;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Workflow.Messaging.Kafka;

/// <summary>The redelivery and dead letter of a message whose handler throws (XD01-541).</summary>
public sealed partial class KafkaIntegrationEventConsumer<TEvent>
{
    private KafkaRedeliveryTracker CreateRedeliveryTracker()
    {
        if (_options.MaxDeliveryAttempts < 1)
        {
            throw new InvalidOperationException("KafkaConsumerOptions.MaxDeliveryAttempts must be at least 1.");
        }

        if (_options.RetryBackoff < TimeSpan.Zero || _options.MaxRetryBackoff < _options.RetryBackoff)
        {
            throw new InvalidOperationException(
                "KafkaConsumerOptions.RetryBackoff must not be negative, nor greater than KafkaConsumerOptions.MaxRetryBackoff.");
        }

        return new KafkaRedeliveryTracker(_options.MaxDeliveryAttempts, _options.RetryBackoff, _options.MaxRetryBackoff);
    }

    private ProducerConfig BuildDeadLetterProducerConfig()
    {
        var config = new ProducerConfig
        {
            BootstrapServers = _options.BootstrapServers,
            ClientId = $"{_options.ConsumerName}.dead-letter",
            Acks = Acks.All,
            // A dead letter that can't be written within this bound leaves its message on the partition, retried later.
            MessageTimeoutMs = 30_000,
        };

        foreach (var (key, value) in _options.AdditionalConfig)
        {
            config.Set(key, value);
        }

        return config;
    }

    private void ResumeDueRedeliveries(IConsumer<string?, byte[]> consumer, KafkaRedeliveryTracker redeliveries)
    {
        if (redeliveries.PendingCount == 0) return;

        foreach (var due in redeliveries.TakeDue(_timeProvider.GetUtcNow()))
        {
            try
            {
                consumer.Resume([due.TopicPartition]);
                consumer.Seek(due);
            }
            catch (KafkaException ex)
            {
                // No longer this consumer's to read (a rebalance under way): its next owner starts from the committed offset.
                redeliveries.Forget([due.TopicPartition]);
                LogRedeliveryResumeFailed(_logger, due.Topic, due.Partition.Value, due.Offset.Value, _options.ConsumerName, ex);
            }
        }
    }

    private async Task HandleFailedDeliveryAsync(
        IConsumer<string?, byte[]> consumer,
        KafkaRedeliveryTracker redeliveries,
        KafkaDeadLetterProducer deadLetters,
        ConsumeResult<string?, byte[]> result,
        IntegrationEnvelope envelope,
        Exception failure,
        CancellationToken stoppingToken)
    {
        var failedAt = _timeProvider.GetUtcNow();
        var decision = redeliveries.RecordFailure(result.TopicPartition, result.Offset, failedAt);
        if (!decision.DeadLetter)
        {
            consumer.Pause([result.TopicPartition]);
            _metrics.RecordRedelivery(result.Topic, _options.GroupId, failure);
            LogRedeliveryScheduled(
                _logger, envelope.MessageId, envelope.MessageType, result.Topic, result.Partition.Value, result.Offset.Value,
                _options.ConsumerName, decision.Attempt, _options.MaxDeliveryAttempts, decision.Delay, failure);
            return;
        }

        var deadLetterTopic = _options.ResolveDeadLetterTopicName();
        var deadLetter = KafkaDeadLetterHeaders.BuildMessage(result, _options, decision.Attempt, failure, failedAt);
        using (var activity = _tracer.StartIntegrationPublishActivity(
            envelope.MessageType,
            envelope.MessageId,
            "kafka",
            deadLetterTopic,
            envelope.CatalogInstanceId,
            ExtractRemoteContext(envelope)))
        {
            activity?.SetTag("geoassets.dead_letter.attempts", decision.Attempt);
            activity?.SetTag("error.type", failure.GetType().FullName);
            try
            {
                await deadLetters.PublishAsync(deadLetterTopic, deadLetter, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception publishFailure) when (publishFailure is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                GeoAssetsActivitySource.RecordException(activity, publishFailure);
                var delay = redeliveries.DeferDeadLetter(result.TopicPartition, _timeProvider.GetUtcNow());
                consumer.Pause([result.TopicPartition]);
                _metrics.RecordDeadLetter(result.Topic, _options.GroupId, failure, KafkaConsumerMetrics.Failed);
                LogDeadLetterFailed(
                    _logger, envelope.MessageId, result.Topic, result.Partition.Value, result.Offset.Value, deadLetterTopic,
                    _options.ConsumerName, delay, publishFailure);
                return;
            }
        }

        _metrics.RecordDeadLetter(result.Topic, _options.GroupId, failure, KafkaConsumerMetrics.Published);
        LogDeadLettered(
            _logger, envelope.MessageId, envelope.MessageType, result.Topic, result.Partition.Value, result.Offset.Value,
            _options.ConsumerName, decision.Attempt, deadLetterTopic, failure);
        redeliveries.Complete(result.TopicPartition);
        consumer.Commit(result);
    }

    [LoggerMessage(
        EventId = 3,
        EventName = "KafkaMessageRedeliveryScheduled",
        Level = LogLevel.Warning,
        Message = "Kafka message {MessageId} ({MessageType}) on '{Topic}' [{Partition}] @{Offset} failed delivery {Attempt} of {MaxAttempts} for consumer '{ConsumerName}'; its partition is paused and the message redelivered in {RetryDelay}.")]
    private static partial void LogRedeliveryScheduled(
        ILogger logger, Guid messageId, string messageType, string topic, int partition, long offset, string consumerName,
        int attempt, int maxAttempts, TimeSpan retryDelay, Exception exception);

    [LoggerMessage(
        EventId = 4,
        EventName = "KafkaMessageDeadLettered",
        Level = LogLevel.Error,
        Message = "Kafka message {MessageId} ({MessageType}) on '{Topic}' [{Partition}] @{Offset} failed all {Attempts} deliveries for consumer '{ConsumerName}' and was published to dead-letter topic '{DeadLetterTopic}'.")]
    private static partial void LogDeadLettered(
        ILogger logger, Guid messageId, string messageType, string topic, int partition, long offset, string consumerName,
        int attempts, string deadLetterTopic, Exception exception);

    [LoggerMessage(
        EventId = 5,
        EventName = "KafkaDeadLetterFailed",
        Level = LogLevel.Error,
        Message = "Kafka message {MessageId} on '{Topic}' [{Partition}] @{Offset} could not be published to dead-letter topic '{DeadLetterTopic}' for consumer '{ConsumerName}'; it stays uncommitted and is redelivered in {RetryDelay}.")]
    private static partial void LogDeadLetterFailed(
        ILogger logger, Guid messageId, string topic, int partition, long offset, string deadLetterTopic, string consumerName,
        TimeSpan retryDelay, Exception exception);

    [LoggerMessage(
        EventId = 6,
        EventName = "KafkaPoisonMessageSkipped",
        Level = LogLevel.Error,
        Message = "Skipping poison Kafka message on '{Topic}' [{Partition}] @{Offset} for consumer '{ConsumerName}': its envelope headers are invalid.")]
    private static partial void LogPoisonMessageSkipped(
        ILogger logger, string topic, int partition, long offset, string consumerName, Exception exception);

    [LoggerMessage(
        EventId = 7,
        EventName = "KafkaFailedMessageGone",
        Level = LogLevel.Warning,
        Message = "The failed Kafka message before '{Topic}' [{Partition}] @{Offset} is no longer in the log (retention) for consumer '{ConsumerName}'; consuming on from there.")]
    private static partial void LogFailedMessageGone(
        ILogger logger, string topic, int partition, long offset, string consumerName);

    [LoggerMessage(
        EventId = 8,
        EventName = "KafkaRedeliveryResumeFailed",
        Level = LogLevel.Warning,
        Message = "Could not resume '{Topic}' [{Partition}] at @{Offset} for consumer '{ConsumerName}'; the partition's next owner reads it again from the committed offset.")]
    private static partial void LogRedeliveryResumeFailed(
        ILogger logger, string topic, int partition, long offset, string consumerName, Exception exception);
}
