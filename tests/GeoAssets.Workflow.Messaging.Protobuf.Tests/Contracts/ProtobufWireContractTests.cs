using System.Reflection;
using FluentAssertions;
using GeoAssets.Core.Messaging;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Workflow.Notifications;
using Xunit;
using static VerifyXunit.Verifier;

namespace GeoAssets.Workflow.Messaging.Protobuf.Tests.Contracts;

/// <summary>
/// XD01-528: the bytes on the broker. Each canonical message (<see cref="ProtobufCanonicalMessages"/>) must serialize to its
/// committed golden bytes (<see cref="ProtobufGoldenWire"/>), and those golden bytes — what a host built from an earlier
/// commit publishes — must still read back as every field of the canonical message. A renumbered tag, a changed wire type,
/// a dropped or remapped field, or a mapping change in <see cref="ProtobufIntegrationMessageSerializer"/> fails one side or
/// both. The golden bytes are never regenerated for an existing field: a new field changes them only by appending its own
/// tag, and the read-back side must keep passing on the previous bytes.
/// </summary>
[Trait("Category", "Contract")]
[Trait("SubCategory", "Messaging")]
public sealed class ProtobufWireContractTests
{
    private readonly ProtobufIntegrationMessageSerializer _serializer = new();

    public static TheoryData<string> Messages => new()
    {
        ProtobufGoldenWire.EnvelopeName,
        ProtobufGoldenWire.OrderStateChangedName,
        ProtobufGoldenWire.BatchRequestedName,
        ProtobufGoldenWire.BatchAppliedName,
        ProtobufGoldenWire.BatchRejectedName,
    };

    [Theory]
    [MemberData(nameof(Messages))]
    public void TheCanonicalMessage_SerializesToItsGoldenBytes(string message)
    {
        var bytes = message switch
        {
            ProtobufGoldenWire.EnvelopeName => _serializer.Serialize(ProtobufCanonicalMessages.Envelope()),
            ProtobufGoldenWire.OrderStateChangedName => _serializer.Serialize(ProtobufCanonicalMessages.OrderStateChanged()),
            ProtobufGoldenWire.BatchRequestedName => _serializer.Serialize(ProtobufCanonicalMessages.BatchRequested()),
            ProtobufGoldenWire.BatchAppliedName => _serializer.Serialize(ProtobufCanonicalMessages.BatchApplied()),
            ProtobufGoldenWire.BatchRejectedName => _serializer.Serialize(ProtobufCanonicalMessages.BatchRejected()),
            _ => throw new ArgumentOutOfRangeException(nameof(message), message, "No canonical message."),
        };

        Convert.ToHexStringLower(bytes).Should().Be(
            ProtobufGoldenWire.Of(message),
            "the {0} wire format is a contract between hosts built from different commits; a changed tag, type or mapping breaks them",
            message);
    }

    [Fact]
    public void TheGoldenEnvelope_ReadsBackAsEveryFieldOfTheCanonicalEnvelope()
    {
        var expected = ProtobufCanonicalMessages.Envelope();

        var actual = _serializer.Deserialize<IntegrationEnvelope>(ProtobufGoldenWire.Bytes(ProtobufGoldenWire.EnvelopeName));

        actual.MessageId.Should().Be(expected.MessageId);
        actual.MessageType.Should().Be(IntegrationEventTypes.AssetMutationBatchRequestedV1);
        actual.SchemaVersion.Should().Be(expected.SchemaVersion);
        actual.PartitionKey.Should().Be(expected.PartitionKey);
        actual.ContentType.Should().Be(ProtobufIntegrationMessageSerializer.ProtobufContentType);
        actual.Payload.ToArray().Should().Equal(expected.Payload.ToArray());
        actual.OccurredAtUtc.Should().Be(ProtobufCanonicalMessages.At);
        actual.CatalogInstanceId.Should().Be(expected.CatalogInstanceId);
        actual.SourceService.Should().Be(expected.SourceService);
        actual.CorrelationId.Should().Be(expected.CorrelationId);
        actual.CausationId.Should().Be(expected.CausationId);
        actual.TraceParent.Should().Be(expected.TraceParent);
        actual.TraceState.Should().Be(expected.TraceState);
        actual.Headers.Should().Equal(expected.Headers!);
    }

    [Fact]
    public void TheGoldenOrderStateChanged_ReadsBackAsEveryFieldOfTheCanonicalEvent()
    {
        var actual = _serializer.Deserialize<OrderStateChangedEvent>(ProtobufGoldenWire.Bytes(ProtobufGoldenWire.OrderStateChangedName));

        actual.Should().BeEquivalentTo(ProtobufCanonicalMessages.OrderStateChanged(), options => options.WithStrictOrdering());
        actual.IsTerminal.Should().BeTrue();
        actual.SourceTenantDomain.Should().Be("coelba.local");
    }

    [Fact]
    public void TheGoldenBatchRequested_ReadsBackAsEveryFieldOfTheCanonicalBatch()
    {
        var actual = _serializer.Deserialize<AssetMutationBatchRequestedEvent>(ProtobufGoldenWire.Bytes(ProtobufGoldenWire.BatchRequestedName));

        actual.Should().BeEquivalentTo(ProtobufCanonicalMessages.BatchRequested(), options => options.WithStrictOrdering());
        actual.Mutations.Select(m => m.Geometry!.Kind).Should().Equal(WireGeometryKind.Point, WireGeometryKind.LineString, WireGeometryKind.Polygon);
        actual.Mutations[0].ExpectedRowVersion.Should().Equal(0x00, 0x00, 0x00, 0x2A);
        actual.Mutations[1].ExpectedRowVersion.Should().BeNull();
        actual.SourceVerticalId.Should().Be("neutral-operator");
    }

    [Fact]
    public void TheGoldenBatchApplied_ReadsBackAsEveryFieldOfTheCanonicalReply()
    {
        var actual = _serializer.Deserialize<AssetBatchAppliedEvent>(ProtobufGoldenWire.Bytes(ProtobufGoldenWire.BatchAppliedName));

        actual.Should().BeEquivalentTo(ProtobufCanonicalMessages.BatchApplied(), options => options.WithStrictOrdering());
        actual.AffectedBounds.Should().Be(new Rfc7946BoundingBox(-38.5020, -12.9720, -38.5014, -12.9714));
    }

    [Fact]
    public void TheGoldenBatchRejected_ReadsBackAsEveryFieldOfTheCanonicalReply()
    {
        var actual = _serializer.Deserialize<AssetMutationBatchRejectedEvent>(ProtobufGoldenWire.Bytes(ProtobufGoldenWire.BatchRejectedName));

        actual.Should().BeEquivalentTo(ProtobufCanonicalMessages.BatchRejected(), options => options.WithStrictOrdering());
    }

    /// <summary>The envelope's <c>message_type</c> values consumers route by: renaming one is as breaking as renumbering a tag.</summary>
    [Fact]
    public Task TheMessageTypeNames_MatchTheVerifiedSnapshot()
    {
        var names = typeof(IntegrationEventTypes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(f => f.Name, f => f.GetRawConstantValue()!.ToString(), StringComparer.Ordinal);

        return Verify(names, ContractSnapshots.Settings());
    }
}
