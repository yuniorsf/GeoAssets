using System.Globalization;
using System.Text;
using Confluent.Kafka;

namespace GeoAssets.Workflow.Messaging.Kafka;

/// <summary>
/// The headers <see cref="KafkaIntegrationEventConsumer{TEvent}"/> adds to a dead letter (XD01-541), next to the original
/// message's own headers (<c>messageId</c>, <c>messageType</c>, <c>traceparent</c>, …, kept as they were): where the message
/// was read from, by which consumer, how many deliveries failed and with what. Values are UTF-8 text.
/// </summary>
public static class KafkaDeadLetterHeaders
{
    /// <summary>The topic the message was read from.</summary>
    public const string OriginalTopic = "dlq-original-topic";

    /// <summary>Its partition (invariant integer).</summary>
    public const string OriginalPartition = "dlq-original-partition";

    /// <summary>Its offset on that partition (invariant integer).</summary>
    public const string OriginalOffset = "dlq-original-offset";

    /// <summary>The consumer group that gave up on it.</summary>
    public const string ConsumerGroup = "dlq-consumer-group";

    /// <summary>The consumer (<see cref="KafkaConsumerOptions.ConsumerName"/>) that gave up on it.</summary>
    public const string ConsumerName = "dlq-consumer-name";

    /// <summary>How many deliveries failed (invariant integer).</summary>
    public const string Attempts = "dlq-attempts";

    /// <summary>The full type name of the last delivery's exception.</summary>
    public const string ExceptionType = "dlq-exception-type";

    /// <summary>The last delivery's exception message, cut at <see cref="MaxExceptionMessageLength"/> characters.</summary>
    public const string ExceptionMessage = "dlq-exception-message";

    /// <summary>When it was dead-lettered (ISO 8601, UTC).</summary>
    public const string FailedAt = "dlq-failed-at";

    /// <summary>The longest <see cref="ExceptionMessage"/> kept.</summary>
    public const int MaxExceptionMessageLength = 1024;

    private static readonly string[] All =
        [OriginalTopic, OriginalPartition, OriginalOffset, ConsumerGroup, ConsumerName, Attempts, ExceptionType, ExceptionMessage, FailedAt];

    /// <summary>
    /// The dead letter of <paramref name="failed"/>: its key, value and timestamp, its headers (any earlier <c>dlq-*</c>
    /// header replaced) and this failure's <c>dlq-*</c> headers.
    /// </summary>
    internal static Message<string?, byte[]> BuildMessage(
        ConsumeResult<string?, byte[]> failed,
        KafkaConsumerOptions options,
        int attempts,
        Exception exception,
        DateTimeOffset failedAt)
    {
        ArgumentNullException.ThrowIfNull(failed);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(exception);

        var original = failed.Message ?? throw new ArgumentException("The consume result holds no message.", nameof(failed));
        var headers = new Headers();
        if (original.Headers is not null)
        {
            foreach (var header in original.Headers)
            {
                if (Array.Exists(All, name => string.Equals(name, header.Key, StringComparison.OrdinalIgnoreCase))) continue;
                headers.Add(header.Key, header.GetValueBytes());
            }
        }

        Add(headers, OriginalTopic, failed.Topic);
        Add(headers, OriginalPartition, failed.Partition.Value.ToString(CultureInfo.InvariantCulture));
        Add(headers, OriginalOffset, failed.Offset.Value.ToString(CultureInfo.InvariantCulture));
        Add(headers, ConsumerGroup, options.GroupId);
        Add(headers, ConsumerName, options.ConsumerName);
        Add(headers, Attempts, attempts.ToString(CultureInfo.InvariantCulture));
        Add(headers, ExceptionType, exception.GetType().FullName ?? exception.GetType().Name);
        Add(headers, ExceptionMessage, Truncate(exception.Message));
        Add(headers, FailedAt, failedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

        return new Message<string?, byte[]>
        {
            Key = original.Key,
            Value = original.Value,
            // A producer sets only a create time: a log-append time is carried over as one.
            Timestamp = original.Timestamp.Type == TimestampType.NotAvailable
                ? Timestamp.Default
                : new Timestamp(original.Timestamp.UnixTimestampMs, TimestampType.CreateTime),
            Headers = headers,
        };
    }

    private static void Add(Headers headers, string key, string value) => headers.Add(key, Encoding.UTF8.GetBytes(value));

    private static string Truncate(string message) =>
        message.Length <= MaxExceptionMessageLength ? message : message[..MaxExceptionMessageLength];
}
