namespace GeoAssets.Workflow.TestKit;

/// <summary>One typed message as it was handed to <see cref="RecordingOutboxWriter.EnqueueAsync"/>.</summary>
public sealed record StagedOutboxMessage(
    Guid MessageId, object Message, string MessageType, string PartitionKey, string? CorrelationId, string? CausationId)
{
    /// <summary>The catalog instance the envelope is addressed to — what a broker consumer's catalog fence reads (XD01-521).</summary>
    public string? CatalogInstanceId { get; init; }
}
