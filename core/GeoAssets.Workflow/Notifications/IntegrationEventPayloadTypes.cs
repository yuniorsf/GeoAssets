using System.Collections.Frozen;
using System.Collections.Immutable;
using GeoAssets.Core.Messaging.Events;

namespace GeoAssets.Workflow.Notifications;

/// <summary>
/// The message types (<see cref="IntegrationEventTypes"/>) each integration event payload is published under (XD01-611) —
/// what the producers pass to the outbox with the payload. A broker consumer typed to one payload uses it to read only its own
/// messages off a shared topic: a message of another type decoded as the payload would fail (and be dead-lettered) or, worse,
/// decode leniently into a garbled event.
/// <para>
/// <see cref="AssetBatchAppliedEvent"/> is the payload of two message types (<see cref="IntegrationEventTypes.AssetBatchAppliedV1"/>
/// and the saga's <see cref="IntegrationEventTypes.AssetMutationBatchAppliedV1"/>), so a consumer of it must name the one it reads.
/// </para>
/// </summary>
public static class IntegrationEventPayloadTypes
{
    private static readonly FrozenDictionary<Type, ImmutableArray<string>> MessageTypes = new Dictionary<Type, ImmutableArray<string>>
    {
        [typeof(OrderStateChangedEvent)] = [IntegrationEventTypes.OrderStateChangedV1],
        [typeof(AssetMutationBatchRequestedEvent)] = [IntegrationEventTypes.AssetMutationBatchRequestedV1],
        [typeof(AssetBatchAppliedEvent)] = [IntegrationEventTypes.AssetBatchAppliedV1, IntegrationEventTypes.AssetMutationBatchAppliedV1],
        [typeof(AssetMutationBatchRejectedEvent)] = [IntegrationEventTypes.AssetMutationBatchRejectedV1],
        [typeof(FeatureCatalogMutatedEvent)] = [IntegrationEventTypes.FeatureCatalogMutatedV1],
        [typeof(TopologyInvalidatedEvent)] = [IntegrationEventTypes.TopologyInvalidatedV1],
        [typeof(TargetsReservedEvent)] = [IntegrationEventTypes.TargetsReservedV1],
        [typeof(TargetsReleasedEvent)] = [IntegrationEventTypes.TargetsReleasedV1],
        [typeof(TargetsCommittedEvent)] = [IntegrationEventTypes.TargetsCommittedV1],
    }.ToFrozenDictionary();

    /// <summary>The payload types this table knows.</summary>
    public static IReadOnlyCollection<Type> PayloadTypes => MessageTypes.Keys;

    /// <summary>The message types <paramref name="payloadType"/> is published under; empty for a type this table doesn't know.</summary>
    public static IReadOnlyList<string> MessageTypesOf(Type payloadType)
    {
        ArgumentNullException.ThrowIfNull(payloadType);
        return MessageTypes.TryGetValue(payloadType, out var messageTypes) ? messageTypes : ImmutableArray<string>.Empty;
    }
}
