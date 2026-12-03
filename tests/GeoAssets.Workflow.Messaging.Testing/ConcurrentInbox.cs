using System.Collections.Concurrent;
using GeoAssets.Core.Messaging;

namespace GeoAssets.Workflow.Messaging.Testing;

/// <summary>A thread-safe in-memory <see cref="IIdempotentInbox"/> for consumers that run without a database.</summary>
public sealed class ConcurrentInbox : IIdempotentInbox
{
    private readonly ConcurrentDictionary<(Guid MessageId, string ConsumerName), string> _processed = new();

    /// <summary>The (message, consumer) pairs recorded as processed.</summary>
    public IReadOnlyCollection<(Guid MessageId, string ConsumerName)> Processed => [.. _processed.Keys];

    public Task<bool> HasProcessedAsync(Guid messageId, string consumerName, CancellationToken ct = default) =>
        Task.FromResult(_processed.ContainsKey((messageId, consumerName)));

    public Task<bool> TryRecordProcessedAsync(
        Guid messageId, string consumerName, string messageType, TimeSpan retentionPeriod, CancellationToken ct = default) =>
        Task.FromResult(_processed.TryAdd((messageId, consumerName), messageType));

    public Task<int> PurgeExpiredAsync(int maxBatchSize, CancellationToken ct = default) => Task.FromResult(0);
}
