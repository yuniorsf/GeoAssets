using GeoAssets.Core.Messaging.Events;
using GeoAssets.E2E.ServiceOrders.Infrastructure;
using GeoAssets.Testing.Oidc;

namespace GeoAssets.E2E.ServiceOrders;

/// <summary>
/// Scenario 5, the catalog's half of the approval saga (ADR-003 D5) over the live broker: an
/// <c>AssetMutationBatchRequestedV1</c> addressed to <c>cemar.local</c> — produced on <c>geoassets.workflow</c> exactly as
/// NeutralOperator.Server's outbox stages an approval's batch (same codec, headers, attribute keys) — is applied by the CEMAR
/// silo alone, under the batch's organization, and answered on the same topic: <c>…mutation-batch-applied.v1</c>, or
/// <c>…-rejected.v1</c> for a pole the silo does not hold. A batch addressed to another silo never touches CEMAR's poles.
/// (The vertical's half — staging, approving and finalizing the order — is <see cref="OccupancyApprovalSagaTests"/>.)
/// </summary>
[Trait("Category", "E2E")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class SiloWriteBackOverBrokerTests
{
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(60);
    private static readonly OidcPersona Operator = OidcPersonas.CemarOperator;
    private const string CemarDomain = OidcPersonas.CemarTenantDomain;

    private static E2EStack Stack => E2EStack.Instance;

    [E2EFact]
    public async Task A_batch_addressed_to_the_CEMAR_silo_is_applied_there_and_answered_applied()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = cts.Token;
        var silo = new SiloFeatures(Stack);
        var topic = new WorkflowTopic(Stack.Compose);
        var pole = (await silo.CreatePolesAsync(Operator, CemarDomain, 1, ct))[0];
        var batch = OccupancyBatch(CemarDomain, pole, "Low", "1");

        await topic.ProduceBatchAsync(batch, batch.SourceOrderId!, traceparent: null, ct);

        var applied = await Poll.UntilAsync(
            "the CEMAR silo's applied reply", ReplyTimeout,
            async token => WorkflowTopic.AppliedReply(await topic.ReadAsync(token), batch.BatchId), describe: null, ct);
        applied.CatalogInstanceId.Should().Be(CemarDomain, "the reply is routed as the batch was");
        applied.OrganizationId.Should().Be(OidcPersonas.CemarOrganizationId);
        applied.SourceOrderId.Should().Be(batch.SourceOrderId);
        applied.AppliedItems.Select(i => i.FeatureId).Should().Equal([pole]);

        var attributes = await silo.AttributesAsync(Operator, CemarDomain, pole, ct);
        attributes.Should().Contain(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["occupancyClass"] = "Low",
            ["occupantCount"] = "1",
            ["occupancyOverCapacity"] = "false",
            ["occupancyUnidentified"] = "false",
        });

        var records = await topic.ReadAsync(ct);
        WorkflowTopic.RejectedReply(records, batch.BatchId).Should().BeNull("no other catalog answered a batch that was not its own");
    }

    [E2EFact]
    public async Task A_batch_naming_a_pole_the_silo_does_not_hold_is_answered_rejected()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = cts.Token;
        var topic = new WorkflowTopic(Stack.Compose);
        var missing = Stack.NextName("e2e-so-missing-pole");
        var batch = OccupancyBatch(CemarDomain, missing, "Low", "1");

        await topic.ProduceBatchAsync(batch, batch.SourceOrderId!, traceparent: null, ct);

        var rejected = await Poll.UntilAsync(
            "the CEMAR silo's rejection", ReplyTimeout,
            async token => WorkflowTopic.RejectedReply(await topic.ReadAsync(token), batch.BatchId), describe: null, ct);
        rejected.CatalogInstanceId.Should().Be(CemarDomain);
        rejected.ReasonCode.Should().Be(AssetMutationBatchRejectionCodes.FeatureNotFound);
        rejected.ConflictingFeatureIds.Should().Equal([missing]);
        WorkflowTopic.AppliedReply(await topic.ReadAsync(ct), batch.BatchId).Should().BeNull("nothing of a rejected batch is applied");
    }

    [E2EFact]
    public async Task A_batch_addressed_to_another_silo_never_touches_the_CEMAR_poles()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = cts.Token;
        var silo = new SiloFeatures(Stack);
        var topic = new WorkflowTopic(Stack.Compose);
        var pole = (await silo.CreatePolesAsync(Operator, CemarDomain, 1, ct))[0];
        var misaddressed = OccupancyBatch(OidcPersonas.CoelbaTenantDomain, pole, "High", "6");

        await topic.ProduceBatchAsync(misaddressed, misaddressed.SourceOrderId!, traceparent: null, ct);

        // Only the catalog it is addressed to answers it — COELBA, which holds no such pole.
        var answer = await Poll.UntilAsync(
            "COELBA's answer", ReplyTimeout,
            async token => WorkflowTopic.RejectedReply(await topic.ReadAsync(token), misaddressed.BatchId), describe: null, ct);
        answer.CatalogInstanceId.Should().Be(OidcPersonas.CoelbaTenantDomain);
        answer.ReasonCode.Should().Be(AssetMutationBatchRejectionCodes.FeatureNotFound);

        WorkflowTopic.AppliedReply(await topic.ReadAsync(ct), misaddressed.BatchId).Should().BeNull("CEMAR fences out another catalog's batch");
        (await silo.AttributesAsync(Operator, CemarDomain, pole, ct)).Should().NotContainKey("occupancyClass");
    }

    /// <summary>
    /// The batch an approval stages for one pole (<c>OccupancyCommitService.AttributesBatch</c>): the four occupancy
    /// attributes, an <c>UpdateAttributes</c> mutation, the owner's organization, addressed to <paramref name="catalog"/>.
    /// </summary>
    private static AssetMutationBatchRequestedEvent OccupancyBatch(string catalog, string pole, string occupancyClass, string occupantCount)
    {
        var orderId = Stack.NextName("e2e-so-batch-order");
        return AssetMutationBatchRequestedEvent.Create(
            catalogInstanceId: catalog,
            organizationId: OidcPersonas.CemarOrganizationId,
            requestedByService: "GeoAssets.Workflow.OccupancyCommit",
            performedByUserId: "e2e-orders-suite",
            mutations:
            [
                new AssetFeatureMutationItem(
                    FeatureId: pole,
                    MutationKind: AssetMutationKind.UpdateAttributes,
                    Name: string.Empty,
                    AssetTypeId: SiloFeatures.PoleAssetTypeId,
                    Description: string.Empty,
                    LayerId: string.Empty,
                    Geometry: null,
                    TopologyEdges: [],
                    CustomAttributes: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["occupancyClass"] = occupancyClass,
                        ["occupantCount"] = occupantCount,
                        ["occupancyOverCapacity"] = "false",
                        ["occupancyUnidentified"] = "false",
                    }),
            ],
            timeProvider: TimeProvider.System,
            sourceOrderId: orderId,
            sourceOrderTypeId: NeutralOperatorOrders.PoleWorkOrderTypeId,
            correlationId: orderId,
            sourceVerticalId: "e2e-orders-suite");
    }
}
