using Confluent.Kafka;

namespace GeoAssets.Workflow.Messaging.Kafka;

/// <summary>
/// The redelivery bookkeeping of one <see cref="KafkaIntegrationEventConsumer{TEvent}"/> (XD01-541): at most one failed
/// message per partition — the partition is paused behind it — with its attempt count and when it is due again. Pure and
/// single-threaded: the consumer's loop (and the rebalance callbacks Confluent runs on that loop's thread) is its only caller.
/// </summary>
internal sealed class KafkaRedeliveryTracker
{
    private readonly Dictionary<TopicPartition, PendingRedelivery> _pending = [];
    private readonly int _maxDeliveryAttempts;
    private readonly TimeSpan _initialBackoff;
    private readonly TimeSpan _maxBackoff;

    public KafkaRedeliveryTracker(int maxDeliveryAttempts, TimeSpan initialBackoff, TimeSpan maxBackoff)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDeliveryAttempts, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(initialBackoff, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBackoff, initialBackoff);

        _maxDeliveryAttempts = maxDeliveryAttempts;
        _initialBackoff = initialBackoff;
        _maxBackoff = maxBackoff;
    }

    /// <summary>The partitions holding a failed message.</summary>
    public int PendingCount => _pending.Count;

    /// <summary>
    /// What to do with a consumed message: process it, hold it (its partition waits on an earlier failed message, which will
    /// be re-read), or process it after noting that the failed message it waited on is no longer in the log.
    /// </summary>
    public KafkaDeliveryGate Gate(TopicPartition partition, Offset offset)
    {
        if (!_pending.TryGetValue(partition, out var pending)) return KafkaDeliveryGate.Process;
        if (pending.Paused) return KafkaDeliveryGate.Hold;
        if (offset.Value <= pending.Offset.Value) return KafkaDeliveryGate.Process;

        // Re-read from the failed offset, the partition returned a later one: the failed message is gone (retention).
        _pending.Remove(partition);
        return KafkaDeliveryGate.FailedMessageGone;
    }

    /// <summary>
    /// Records a failed delivery of the message at <paramref name="offset"/>: the attempt it was, and either the pause before
    /// its redelivery (the partition is then held until <see cref="TakeDue"/> returns it) or that it is to be dead-lettered.
    /// </summary>
    public KafkaRedeliveryDecision RecordFailure(TopicPartition partition, Offset offset, DateTimeOffset now)
    {
        var attempt = _pending.TryGetValue(partition, out var pending) && pending.Offset == offset ? pending.Attempts + 1 : 1;
        if (attempt >= _maxDeliveryAttempts)
        {
            _pending[partition] = new PendingRedelivery(offset, attempt, now, Paused: false);
            return new KafkaRedeliveryDecision(attempt, DeadLetter: true, TimeSpan.Zero);
        }

        var delay = BackoffFor(attempt);
        _pending[partition] = new PendingRedelivery(offset, attempt, now + delay, Paused: true);
        return new KafkaRedeliveryDecision(attempt, DeadLetter: false, delay);
    }

    /// <summary>The message could not be dead-lettered: it is held and redelivered after the longest backoff.</summary>
    public TimeSpan DeferDeadLetter(TopicPartition partition, DateTimeOffset now)
    {
        if (_pending.TryGetValue(partition, out var pending))
        {
            _pending[partition] = pending with { DueAt = now + _maxBackoff, Paused = true };
        }

        return _maxBackoff;
    }

    /// <summary>The partition's failed message was handled or dead-lettered.</summary>
    public void Complete(TopicPartition partition) => _pending.Remove(partition);

    /// <summary>The partitions left this consumer (a rebalance): their next owner starts from the committed offset.</summary>
    public void Forget(IEnumerable<TopicPartition> partitions)
    {
        ArgumentNullException.ThrowIfNull(partitions);
        foreach (var partition in partitions) _pending.Remove(partition);
    }

    /// <summary>The held partitions due again at <paramref name="now"/>, each with the offset to re-read; no longer held.</summary>
    public IReadOnlyList<TopicPartitionOffset> TakeDue(DateTimeOffset now)
    {
        List<TopicPartitionOffset>? due = null;
        foreach (var (partition, pending) in _pending)
        {
            if (pending.Paused && pending.DueAt <= now)
            {
                (due ??= []).Add(new TopicPartitionOffset(partition, pending.Offset));
            }
        }

        if (due is null) return [];
        foreach (var resumed in due)
        {
            _pending[resumed.TopicPartition] = _pending[resumed.TopicPartition] with { Paused = false };
        }

        return due;
    }

    /// <summary>The pause after the <paramref name="attempt"/>-th failure: the initial backoff doubled per further failure, capped.</summary>
    internal TimeSpan BackoffFor(int attempt)
    {
        var delay = _initialBackoff;
        for (var i = 1; i < attempt && delay < _maxBackoff; i++)
        {
            delay = delay > _maxBackoff / 2 ? _maxBackoff : delay * 2;
        }

        return delay > _maxBackoff ? _maxBackoff : delay;
    }

    private sealed record PendingRedelivery(Offset Offset, int Attempts, DateTimeOffset DueAt, bool Paused);
}
