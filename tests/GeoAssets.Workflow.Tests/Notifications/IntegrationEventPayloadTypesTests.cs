using System.Reflection;
using FluentAssertions;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Workflow.Notifications;
using Xunit;

namespace GeoAssets.Workflow.Tests.Notifications;

/// <summary>
/// <see cref="IntegrationEventPayloadTypes"/> (XD01-611): the message types each integration payload is published under —
/// what a broker consumer typed to one payload reads off a shared topic when it names no types of its own.
/// </summary>
public sealed class IntegrationEventPayloadTypesTests
{
    private static IEnumerable<string> EveryMessageType() =>
        typeof(IntegrationEventTypes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);

    [Fact]
    public void EveryMessageType_IsThePublishedTypeOfExactlyOnePayload()
    {
        var mapped = IntegrationEventPayloadTypes.PayloadTypes.SelectMany(IntegrationEventPayloadTypes.MessageTypesOf).ToList();

        mapped.Should().OnlyHaveUniqueItems("a message type is decoded as one payload only");
        mapped.Should().BeEquivalentTo(EveryMessageType(), "a new message type needs its payload here, or its consumers decode nothing");
    }

    [Theory]
    [InlineData(typeof(OrderStateChangedEvent), IntegrationEventTypes.OrderStateChangedV1)]
    [InlineData(typeof(AssetMutationBatchRequestedEvent), IntegrationEventTypes.AssetMutationBatchRequestedV1)]
    [InlineData(typeof(AssetMutationBatchRejectedEvent), IntegrationEventTypes.AssetMutationBatchRejectedV1)]
    [InlineData(typeof(FeatureCatalogMutatedEvent), IntegrationEventTypes.FeatureCatalogMutatedV1)]
    [InlineData(typeof(TopologyInvalidatedEvent), IntegrationEventTypes.TopologyInvalidatedV1)]
    [InlineData(typeof(TargetsReservedEvent), IntegrationEventTypes.TargetsReservedV1)]
    [InlineData(typeof(TargetsReleasedEvent), IntegrationEventTypes.TargetsReleasedV1)]
    [InlineData(typeof(TargetsCommittedEvent), IntegrationEventTypes.TargetsCommittedV1)]
    public void MessageTypesOf_APayloadOfOneType_IsThatType(Type payloadType, string messageType) =>
        IntegrationEventPayloadTypes.MessageTypesOf(payloadType).Should().Equal(messageType);

    [Fact]
    public void MessageTypesOf_TheAppliedBatch_IsBothOfItsTypes()
    {
        IntegrationEventPayloadTypes.MessageTypesOf(typeof(AssetBatchAppliedEvent)).Should().BeEquivalentTo(
            IntegrationEventTypes.AssetBatchAppliedV1, IntegrationEventTypes.AssetMutationBatchAppliedV1);
    }

    [Fact]
    public void MessageTypesOf_AnUnknownType_IsEmpty()
    {
        IntegrationEventPayloadTypes.MessageTypesOf(typeof(string)).Should().BeEmpty();
        IntegrationEventPayloadTypes.MessageTypesOf(typeof(TargetLedgerEvent)).Should().BeEmpty("only the concrete payloads are published");
    }

    [Fact]
    public void MessageTypesOf_Null_Throws()
    {
        var act = () => IntegrationEventPayloadTypes.MessageTypesOf(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
