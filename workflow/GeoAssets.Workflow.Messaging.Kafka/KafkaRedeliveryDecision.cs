namespace GeoAssets.Workflow.Messaging.Kafka;

/// <summary>A failed delivery's outcome: its 1-based attempt, and either the pause before the next one or a dead letter.</summary>
internal sealed record KafkaRedeliveryDecision(int Attempt, bool DeadLetter, TimeSpan Delay);
