using System.Net;
using GeoAssets.E2E.ServiceOrders.Infrastructure;
using GeoAssets.Testing.Oidc;

namespace GeoAssets.E2E.ServiceOrders;

/// <summary>
/// Scenario 2 (ADR-003 D1/D2, the running-app check): a CEMAR operator creates a pole-work order on the CEMAR silo's poles
/// through the gateway at NeutralOperator's descriptor route, reserves them, and walks the order to its end. The order keeps
/// its source; its targets are reserved in the <b>silo's</b> ledger (never the kernel's) and released there when it closes.
/// </summary>
[Trait("Category", "E2E")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class SiloOrderLifecycleTests
{
    private const string Vertical = "neutral-operator";

    private static readonly OidcPersona Operator = OidcPersonas.CemarOperator;
    private static readonly Guid Cemar = OidcPersonas.CemarOrganizationId;
    private const string CemarDomain = OidcPersonas.CemarTenantDomain;

    private static E2EStack Stack => E2EStack.Instance;

    [E2EFact]
    public async Task A_silo_order_keeps_its_source_reserves_on_the_silo_ledger_and_releases_there_when_it_closes()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = cts.Token;
        var orders = new NeutralOperatorOrders(Stack);
        var ledger = new TargetLedger(Stack);
        var poles = await new SiloFeatures(Stack).CreatePolesAsync(Operator, CemarDomain, 2, ct);
        var orderId = Guid.NewGuid().ToString("D");

        // Create: 201, owned by the caller's organization, sourced from the silo.
        (await orders.CreateAsync(Operator, orderId, CemarDomain, ct)).Status.Should().Be(HttpStatusCode.Created);
        var created = (await orders.GetAsync(Operator, orderId, ct)).Json!;
        created["status"]!.GetValue<string>().Should().Be("Draft");
        created["sourceTenantDomain"]!.GetValue<string>().Should().Be(CemarDomain);
        created["organizationId"]!.GetValue<string>().Should().Be(Cemar.ToString("D"));
        (await Stack.Compose.QueryAsync(
                "geoassets_neutral_operator",
                $"SELECT \"SourceTenantDomain\", \"OrganizationId\" FROM \"ServiceOrders\" WHERE \"Id\" = '{orderId}'", ct))
            .Should().ContainSingle().Which.Should().Equal(CemarDomain, Cemar.ToString("D"));

        // Reserve: the silo resolves its own poles and holds them in its ledger.
        var applied = await orders.ApplySelectionAsync(Operator, orderId, poles, ct);
        applied.Status.Should().Be(HttpStatusCode.OK, applied.ToString());
        applied.Json!["added"]!.GetValue<int>().Should().Be(2);
        applied.Json!["notFoundValues"]!.AsArray().Should().BeEmpty();

        TargetLedger.OpenFeatureIds(await ledger.UsagesAsync(CemarDomain, Vertical, orderId, Cemar, ct))
            .Should().BeEquivalentTo(poles, "the silo's ledger holds the order's poles");
        var kernelUsages = await ledger.UsagesAsync(tenantDomain: null, Vertical, orderId, Cemar, ct);
        kernelUsages.Status.Should().Be(HttpStatusCode.NotFound, "the kernel's ledger holds nothing of a silo order: {0}", kernelUsages);
        (await LedgerTable.RowsAsync(Stack.Compose, "geoassets_cemar", orderId, ct)).Should().BeEquivalentTo(
            poles.Select(p => new LedgerTable.Row(p, Cemar.ToString("D"), Released: false)));
        (await LedgerTable.RowsAsync(Stack.Compose, "geoassets", orderId, ct)).Should().BeEmpty();

        var targets = (await orders.TargetsAsync(Operator, orderId, ct)).Json!["items"]!.AsArray();
        targets.Select(t => t!["featureId"]!.GetValue<string>()).Should().BeEquivalentTo(poles, "NeutralOperator mirrors the reservation");

        // Walk the order: an edge the type does not have is refused, then dispatch → execute → complete → approve.
        (await orders.ActAsync(Operator, orderId, "Complete", "Completed", ct)).Status
            .Should().Be(HttpStatusCode.BadRequest, "Draft → Completed is no transition of shared-use pole work");

        await StepAsync(orders, orderId, "Dispatch", "Pending", ct);
        await StepAsync(orders, orderId, "Execute", "InProgress", ct);
        await StepAsync(orders, orderId, "Complete", "Completed", ct);

        // Approving with nothing staged closes the order at once (no catalog write to wait for).
        var approve = await orders.ActAsync(Operator, orderId, "Approve", resultingStatus: null, ct);
        approve.Status.Should().Be(HttpStatusCode.NoContent, approve.ToString());
        (await orders.GetAsync(Operator, orderId, ct)).Json!["status"]!.GetValue<string>().Should().Be("Approved");

        // Closed: released on the silo — through NeutralOperator's lifecycle hook, over the gateway.
        (await LedgerTable.RowsAsync(Stack.Compose, "geoassets_cemar", orderId, ct)).Should().BeEquivalentTo(
            poles.Select(p => new LedgerTable.Row(p, Cemar.ToString("D"), Released: true)));
        TargetLedger.OpenFeatureIds(await ledger.UsagesAsync(CemarDomain, Vertical, orderId, Cemar, ct)).Should().BeEmpty();
    }

    private static async Task StepAsync(NeutralOperatorOrders orders, string orderId, string action, string status, CancellationToken ct)
    {
        var step = await orders.ActAsync(Operator, orderId, action, status, ct);
        step.Status.Should().Be(HttpStatusCode.NoContent, step.ToString());
        (await orders.GetAsync(Operator, orderId, ct)).Json!["status"]!.GetValue<string>().Should().Be(status);
    }
}
