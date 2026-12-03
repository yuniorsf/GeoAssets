using FluentAssertions;
using GeoAssets.Workflow.Messaging.Protobuf.V1;
using Google.Protobuf.Reflection;
using Xunit;
using static VerifyXunit.Verifier;

namespace GeoAssets.Workflow.Messaging.Protobuf.Tests.Contracts;

/// <summary>
/// XD01-528: the schema of the messages the hosts exchange over the brokers — the envelope, <c>OrderStateChangedV1</c> and
/// the target-ledger events, <c>AssetMutationBatchRequestedV1</c> and its applied/rejected replies, the catalog events — pinned
/// as each <c>.proto</c> file's compiled descriptor (<see cref="ProtobufDescriptorText"/>). Renumbering a field, changing its
/// type or label, removing or renaming it, or touching an enum value fails here, whatever the serializer's round trips say;
/// a deliberate, compatible change (a new field on a new number) is accepted by replacing the snapshot. The wire-level
/// check of the same contracts is <see cref="ProtobufWireContractTests"/>; <c>buf breaking</c> (Protos/buf.yaml) is CI's.
/// </summary>
[Trait("Category", "Contract")]
[Trait("SubCategory", "Messaging")]
public sealed class ProtobufDescriptorContractTests
{
    public static TheoryData<string> ProtoFiles => new() { "envelope", "workflow_events", "asset_events" };

    [Theory]
    [MemberData(nameof(ProtoFiles))]
    public Task TheCompiledDescriptor_MatchesTheVerifiedSnapshot(string protoFile)
    {
        var descriptor = protoFile switch
        {
            "envelope" => EnvelopeReflection.Descriptor,
            "workflow_events" => WorkflowEventsReflection.Descriptor,
            "asset_events" => AssetEventsReflection.Descriptor,
            _ => throw new ArgumentOutOfRangeException(nameof(protoFile), protoFile, "Not a contract .proto file."),
        };

        return Verify(ProtobufDescriptorText.Render(descriptor), ContractSnapshots.Settings()).UseParameters(protoFile);
    }

    [Fact]
    public void EveryProtoFileOfTheContractPackage_IsSnapshotted()
    {
        FileDescriptor[] files = [EnvelopeReflection.Descriptor, WorkflowEventsReflection.Descriptor, AssetEventsReflection.Descriptor];
        var snapshotted = files.Select(f => f.Name).Order(StringComparer.Ordinal).ToList();

        var compiled = typeof(EnvelopeReflection).Assembly.GetTypes()
            .Where(t => t.Name.EndsWith("Reflection", StringComparison.Ordinal) && string.Equals(t.Namespace, typeof(EnvelopeReflection).Namespace, StringComparison.Ordinal))
            .Select(t => ((FileDescriptor)t.GetProperty("Descriptor")!.GetValue(null)!).Name)
            .Order(StringComparer.Ordinal)
            .ToList();

        snapshotted.Should().Equal(compiled, "a new .proto file of the contract package needs its descriptor snapshot");
    }
}
