namespace GeoAssets.Workflow.Messaging.Kafka;

/// <summary>What <see cref="KafkaRedeliveryTracker.Gate"/> says to do with a consumed message.</summary>
internal enum KafkaDeliveryGate
{
    Process,
    Hold,
    FailedMessageGone,
}
