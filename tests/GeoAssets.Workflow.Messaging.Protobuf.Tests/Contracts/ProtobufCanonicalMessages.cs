using GeoAssets.Core.Messaging;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Workflow.Notifications;

namespace GeoAssets.Workflow.Messaging.Protobuf.Tests.Contracts;

/// <summary>
/// XD01-528: one instance of each cross-host message with every field set (optional ones included, maps and repeated
/// fields with more than one entry), whose Protobuf bytes are <see cref="ProtobufGoldenWire"/>. Fixed values only — the bytes
/// must be the same on every machine and run.
/// </summary>
internal static class ProtobufCanonicalMessages
{
    public static readonly DateTimeOffset At = new(2026, 12, 3, 10, 15, 30, 123, TimeSpan.Zero);
    public static readonly Guid MessageId = Guid.Parse("52800000-0000-4000-8000-000000000001");
    public static readonly Guid BatchId = Guid.Parse("52800000-0000-4000-8000-0000000000b1");
    public static readonly Guid OrganizationId = Guid.Parse("52800000-0000-4000-8000-0000000000a1");

    public static IntegrationEnvelope Envelope() => new(
        MessageId: MessageId,
        MessageType: IntegrationEventTypes.AssetMutationBatchRequestedV1,
        SchemaVersion: IntegrationEventTypes.CurrentSchemaVersion,
        PartitionKey: "coelba.local:" + BatchId.ToString("D"),
        ContentType: ProtobufIntegrationMessageSerializer.ProtobufContentType,
        Payload: new byte[] { 0x0A, 0x03, 0x62, 0x31, 0x00, 0xFF },
        OccurredAtUtc: At,
        CatalogInstanceId: "coelba.local",
        SourceService: "geoassets-neutral-operator",
        CorrelationId: "corr-528",
        CausationId: "cause-528",
        TraceParent: "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
        TraceState: "vendor=528",
        Headers: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["x-region"] = "northeast",
            ["x-priority"] = "1",
        });

    public static OrderStateChangedEvent OrderStateChanged() => new(
        OrderId: "ord-528",
        OrderTypeId: "shared-use-pole-work",
        PreviousStatus: "UnderReview",
        NewStatus: "Approved",
        PerformedBy: "reviewer-7",
        OccurredAt: At,
        CorrelationId: "corr-528",
        Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["occupancy.apply.state"] = "applied",
            ["channel"] = "dispatch",
        },
        VerticalId: "neutral-operator",
        IsTerminal: true,
        OrganizationId: OrganizationId,
        SourceTenantDomain: "coelba.local");

    public static AssetMutationBatchRequestedEvent BatchRequested() => new(
        BatchId: BatchId,
        CatalogInstanceId: "coelba.local",
        OrganizationId: OrganizationId,
        RequestedByService: "GeoAssets.Workflow.OccupancyCommit",
        PerformedByUserId: "reviewer-7",
        SourceOrderId: "ord-528",
        SourceOrderTypeId: "shared-use-pole-work",
        ScopeId: "zone-4",
        Mutations:
        [
            new AssetFeatureMutationItem(
                FeatureId: "pole-1",
                MutationKind: AssetMutationKind.UpsertFeature,
                Name: "Pole 1",
                AssetTypeId: "pole",
                Description: "Concrete pole",
                LayerId: "poles",
                Geometry: AssetGeometrySnapshot.Point(-38.5014, -12.9714),
                TopologyEdges:
                [
                    new TopoEdgeSnapshot("pole-2", "span", 42.5, new Dictionary<string, string>(StringComparer.Ordinal) { ["circuit"] = "C1", ["phase"] = "A" }),
                    new TopoEdgeSnapshot("pole-3", "span"),
                ],
                CustomAttributes: new Dictionary<string, string>(StringComparer.Ordinal) { ["occupancy.state"] = "pending", ["height"] = "11" },
                ExpectedRowVersion: [0x00, 0x00, 0x00, 0x2A]),
            new AssetFeatureMutationItem(
                FeatureId: "span-1",
                MutationKind: AssetMutationKind.UpdateAttributes,
                Name: "Span 1",
                AssetTypeId: "span",
                Description: string.Empty,
                LayerId: "spans",
                Geometry: AssetGeometrySnapshot.LineString([[-38.5014, -12.9714], [-38.5020, -12.9720]]),
                TopologyEdges: [],
                CustomAttributes: new Dictionary<string, string>(StringComparer.Ordinal) { ["cable"] = "fiber" }),
            new AssetFeatureMutationItem(
                FeatureId: "area-1",
                MutationKind: AssetMutationKind.Decommission,
                Name: "Area 1",
                AssetTypeId: "area",
                Description: "Retired",
                LayerId: "areas",
                Geometry: AssetGeometrySnapshot.Polygon([[[0, 0], [1, 0], [1, 1], [0, 0]]], srid: 4674),
                TopologyEdges: [],
                CustomAttributes: new Dictionary<string, string>(StringComparer.Ordinal)),
        ],
        RequestedAtUtc: At,
        CorrelationId: "corr-528",
        SourceVerticalId: "neutral-operator");

    public static AssetBatchAppliedEvent BatchApplied() => new(
        BatchId: BatchId,
        CatalogInstanceId: "coelba.local",
        OrganizationId: OrganizationId,
        RequestedByService: "GeoAssets.Workflow.OccupancyCommit",
        AppliedByUserId: "reviewer-7",
        SourceOrderId: "ord-528",
        SourceOrderTypeId: "shared-use-pole-work",
        ScopeId: "zone-4",
        AppliedItems:
        [
            new AssetBatchAppliedItem("pole-1", AssetMutationKind.UpsertFeature, "pole", [0x00, 0x00, 0x00, 0x2B]),
            new AssetBatchAppliedItem("span-1", AssetMutationKind.UpdateAttributes, "span", [0x00, 0x00, 0x01, 0x00]),
        ],
        AffectedBounds: new Rfc7946BoundingBox(-38.5020, -12.9720, -38.5014, -12.9714),
        AppliedAtUtc: At,
        CorrelationId: "corr-528",
        SourceVerticalId: "neutral-operator");

    public static AssetMutationBatchRejectedEvent BatchRejected() => new(
        BatchId: BatchId,
        CatalogInstanceId: "coelba.local",
        OrganizationId: OrganizationId,
        RequestedByService: "GeoAssets.Workflow.OccupancyCommit",
        SourceOrderId: "ord-528",
        SourceOrderTypeId: "shared-use-pole-work",
        ScopeId: "zone-4",
        ReasonCode: AssetMutationBatchRejectionCodes.FeatureNotFound,
        Reason: "Feature 'pole-9' not found for UpdateAttributes.",
        ConflictingFeatureIds: ["pole-9", "pole-12"],
        RejectedAtUtc: At,
        CorrelationId: "corr-528",
        SourceVerticalId: "neutral-operator");
}
