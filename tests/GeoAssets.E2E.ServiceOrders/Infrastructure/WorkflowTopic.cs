using GeoAssets.Core.Messaging.Events;
using GeoAssets.Workflow.Messaging.Protobuf;

namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>
/// The stack's shared workflow topic (<c>geoassets.workflow</c> on Redpanda) through <c>rpk</c> in the broker's container.
/// <see cref="ProduceBatchAsync"/> writes an <see cref="AssetMutationBatchRequestedEvent"/> exactly as NeutralOperator.Server's
/// outbox does (protobuf value, the envelope headers <c>KafkaIntegrationEventPublisher</c> sets, keyed by the order);
/// <see cref="ReadAsync"/> reads every record back with its headers, decoding values with the same codec.
/// </summary>
internal sealed class WorkflowTopic(ComposeCli compose)
{
    public const string TopicName = "geoassets.workflow";

    private static readonly ProtobufIntegrationMessageSerializer Codec = new();

    /// <summary>Produces <paramref name="batch"/>, addressed (header <c>catalogInstanceId</c>) to its catalog instance.</summary>
    public Task ProduceBatchAsync(AssetMutationBatchRequestedEvent batch, string partitionKey, string? traceparent, CancellationToken ct)
    {
        var arguments = new List<string>
        {
            "rpk", "topic", "produce", TopicName,
            "-k", partitionKey,
            "-H", $"messageId:{Guid.NewGuid():D}",
            "-H", $"messageType:{IntegrationEventTypes.AssetMutationBatchRequestedV1}",
            "-H", "schemaVersion:1",
            "-H", $"contentType:{ProtobufIntegrationMessageSerializer.ProtobufContentType}",
            "-H", $"catalogInstanceId:{batch.CatalogInstanceId}",
            "-H", "sourceService:GeoAssets.E2E.ServiceOrders",
        };
        if (batch.CorrelationId is { } correlationId)
            arguments.AddRange(["-H", $"correlationId:{correlationId}"]);
        if (traceparent is not null)
            arguments.AddRange(["-H", $"traceparent:{traceparent}"]);
        arguments.AddRange(["-f", "%v{base64}\n"]);

        return compose.ExecAsync("redpanda", arguments, Convert.ToBase64String(Codec.Serialize(batch)) + "\n", ct);
    }

    /// <summary>Every record now on the topic, from the start to its current end.</summary>
    public async Task<IReadOnlyList<TopicRecord>> ReadAsync(CancellationToken ct)
    {
        var output = await compose.ExecAsync(
            "redpanda",
            ["rpk", "topic", "consume", TopicName, "-o", ":end", "-f", "%h{%k=%v\u001e}\u001f%v{base64}\n"],
            standardInput: null,
            ct);

        var records = new List<TopicRecord>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = line.IndexOf('\u001f', StringComparison.Ordinal);
            if (split < 0) continue;

            var headers = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var header in line[..split].Split('\u001e', StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = header.IndexOf('=', StringComparison.Ordinal);
                if (equals > 0) headers[header[..equals]] = header[(equals + 1)..];
            }

            records.Add(new TopicRecord(headers, Convert.FromBase64String(line[(split + 1)..].Trim())));
        }

        return records;
    }

    /// <summary>The applied reply to <paramref name="batchId"/>, when one is on the topic.</summary>
    public static AssetBatchAppliedEvent? AppliedReply(IReadOnlyList<TopicRecord> records, Guid batchId) =>
        records
            .Where(r => string.Equals(r.MessageType, IntegrationEventTypes.AssetMutationBatchAppliedV1, StringComparison.Ordinal))
            .Select(r => Codec.Deserialize<AssetBatchAppliedEvent>(r.Value))
            .FirstOrDefault(e => e.BatchId == batchId);

    /// <summary>The rejection of <paramref name="batchId"/>, when one is on the topic.</summary>
    public static AssetMutationBatchRejectedEvent? RejectedReply(IReadOnlyList<TopicRecord> records, Guid batchId) =>
        records
            .Where(r => string.Equals(r.MessageType, IntegrationEventTypes.AssetMutationBatchRejectedV1, StringComparison.Ordinal))
            .Select(r => Codec.Deserialize<AssetMutationBatchRejectedEvent>(r.Value))
            .FirstOrDefault(e => e.BatchId == batchId);

    /// <summary>The batches requested on the topic for <paramref name="orderId"/> (what an approval of that order staged).</summary>
    public static IReadOnlyList<AssetMutationBatchRequestedEvent> RequestedBatches(IReadOnlyList<TopicRecord> records, string orderId) =>
        [.. records
            .Where(r => string.Equals(r.MessageType, IntegrationEventTypes.AssetMutationBatchRequestedV1, StringComparison.Ordinal))
            .Select(r => Codec.Deserialize<AssetMutationBatchRequestedEvent>(r.Value))
            .Where(e => string.Equals(e.SourceOrderId, orderId, StringComparison.Ordinal))];
}
