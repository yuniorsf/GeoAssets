using System.Net;
using System.Text.Json.Nodes;
using GeoAssets.E2E.ServiceOrders.Infrastructure;
using GeoAssets.Testing.Oidc;

namespace GeoAssets.E2E.ServiceOrders;

/// <summary>
/// Scenario 5 end to end, the vertical's half of the approval saga (XD01-383 over ADR-003 D5): the CEMAR operator stages an
/// occupancy change on a silo pole of a completed pole-work order and approves it; NeutralOperator.Server writes the pole's
/// occupancy as pending, stages <c>AssetMutationBatchRequestedV1</c> addressed to <c>cemar.local</c>, the CEMAR silo applies
/// it and answers applied, and the order reaches <c>Approved</c> with the pole's attributes changed on the silo and its
/// targets released there.
///
/// <para><b>Blocked today</b> (<see cref="Defect"/>): NeutralOperator.Server cannot stage occupancy for any caller, so the
/// saga never starts from its API. The broker half is covered by <see cref="SiloWriteBackOverBrokerTests"/>.</para>
/// </summary>
[Trait("Category", "E2E")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class OccupancyApprovalSagaTests
{
    public const string Defect =
        "NeutralOperator.Server cannot stage occupancy: (1) it registers no IAssetProvider, so no target is a pole by its " +
        "'occupiable-support' role (422 occupancy.not-a-pole) unless the deprecated Workflow:Occupancy:PoleAssetTypeIds is set; " +
        "(2) its HttpTenantContext reads the caller's organization from a token claim no ClaimMapping is configured for " +
        "(never the kernel-resolved organization), so the NeutralOperatorDbContext stores refuse the change set " +
        "(400 validation.failed 'The change set belongs to another organization than the store's').";

    private static readonly TimeSpan SagaTimeout = TimeSpan.FromSeconds(90);
    private static readonly OidcPersona Operator = OidcPersonas.CemarOperator;
    private const string CemarDomain = OidcPersonas.CemarTenantDomain;

    private static E2EStack Stack => E2EStack.Instance;

    [KnownDefectFact(Defect)]
    public async Task Approving_staged_occupancy_writes_it_back_on_the_silo_and_approves_the_order()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = cts.Token;
        var orders = new NeutralOperatorOrders(Stack);
        var silo = new SiloFeatures(Stack);
        var pole = (await silo.CreatePolesAsync(Operator, CemarDomain, 1, ct))[0];
        var orderId = Guid.NewGuid().ToString("D");

        (await orders.CreateAsync(Operator, orderId, CemarDomain, ct)).Status.Should().Be(HttpStatusCode.Created);
        (await orders.ApplySelectionAsync(Operator, orderId, [pole], ct)).Status.Should().Be(HttpStatusCode.OK);
        (await orders.ActAsync(Operator, orderId, "Dispatch", "Pending", ct)).Status.Should().Be(HttpStatusCode.NoContent);
        (await orders.ActAsync(Operator, orderId, "Execute", "InProgress", ct)).Status.Should().Be(HttpStatusCode.NoContent);

        var targetId = (await orders.TargetsAsync(Operator, orderId, ct)).Json!["items"]![0]!["id"]!.GetValue<string>();
        var staged = await orders.StageOccupancyAsync(Operator, orderId, targetId, OneContractedOccupant(), ct);
        staged.Status.Should().Be(HttpStatusCode.OK, staged.ToString());

        (await orders.ActAsync(Operator, orderId, "Complete", "Completed", ct)).Status.Should().Be(HttpStatusCode.NoContent);
        var approve = await orders.ActAsync(Operator, orderId, "Approve", resultingStatus: null, ct);
        approve.Status.Should().Be(HttpStatusCode.NoContent, approve.ToString());

        // Approved, awaiting apply → the silo applies → Approved.
        var approved = await Poll.UntilAsync(
            "the order to be approved", SagaTimeout,
            async token =>
            {
                var order = (await orders.GetAsync(Operator, orderId, token)).Json;
                return string.Equals(order?["status"]?.GetValue<string>(), "Approved", StringComparison.Ordinal) ? order : null;
            },
            describe: null, ct);
        (approved["attributes"]?["occupancy.apply.state"]?.GetValue<string>()).Should().Be("applied");

        var requested = WorkflowTopic.RequestedBatches(await new WorkflowTopic(Stack.Compose).ReadAsync(ct), orderId);
        requested.Should().ContainSingle().Which.CatalogInstanceId.Should().Be(CemarDomain, "the batch is addressed to the order's source");

        (await silo.AttributesAsync(Operator, CemarDomain, pole, ct)).Should().Contain("occupancyClass", "Low");
        var committed = await orders.ChangeSetsAsync(Operator, orderId, "Committed", ct);
        ((JsonArray)committed.Json!["items"]!).Should().ContainSingle();
        (await LedgerTable.RowsAsync(Stack.Compose, "geoassets_cemar", orderId, ct)).Should().OnlyContain(r => r.Released);
    }

    /// <summary>One Add on regulated slot 1: an authorized, contracted occupant (the NeutralOperator organization).</summary>
    private static JsonArray OneContractedOccupant() =>
    [
        new JsonObject
        {
            ["kind"] = 0, // OccupancyChangeKind.Add
            ["slotIndex"] = 1,
            ["entryId"] = Guid.NewGuid().ToString("D"),
            ["status"] = 1, // PoleAttachmentOccupantStatus.AuthorizedContracted
            ["occupantOrganizationId"] = OidcPersonas.NeutralOperatorOrganizationId.ToString("D"),
            ["cableDiameterMm"] = 12.5,
            ["cableLoadDaN"] = 30,
        },
    ];
}
