using System.Net;
using System.Text.Json.Nodes;
using GeoAssets.E2E.ServiceOrders.Infrastructure;
using GeoAssets.Testing.Oidc;

namespace GeoAssets.E2E.ServiceOrders;

/// <summary>
/// Scenario 4 (strategy §4, assertion 2; ADR-003 D1/D4): another distributor's operator — or a vertical's reviewer outside
/// the order's organization — cannot read, act on or add to a CEMAR order (the organization gate answers exactly as for an
/// unknown order, <c>404 orders.not-found</c>), cannot read the CEMAR silo's poles, and the ledger answers nothing of the
/// order for another organization. Creating an order on a silo checks its source.
/// </summary>
[Trait("Category", "E2E")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class CrossTenantIsolationTests
{
    private static readonly OidcPersona Cemar = OidcPersonas.CemarOperator;
    private static readonly OidcPersona Coelba = OidcPersonas.CoelbaOperator;
    private const string CemarDomain = OidcPersonas.CemarTenantDomain;

    private static E2EStack Stack => E2EStack.Instance;

    [E2EFact]
    public async Task Callers_of_other_organizations_see_nothing_of_a_CEMAR_order_its_targets_or_its_poles()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = cts.Token;
        var orders = new NeutralOperatorOrders(Stack);
        var silo = new SiloFeatures(Stack);
        var pole = (await silo.CreatePolesAsync(Cemar, CemarDomain, 1, ct))[0];
        var orderId = Guid.NewGuid().ToString("D");
        (await orders.CreateAsync(Cemar, orderId, CemarDomain, ct)).Status.Should().Be(HttpStatusCode.Created);
        (await orders.ApplySelectionAsync(Cemar, orderId, [pole], ct)).Status.Should().Be(HttpStatusCode.OK);

        foreach (var outsider in new[] { Coelba, OidcPersonas.NeutralOperatorReviewer })
        {
            var read = await orders.GetAsync(outsider, orderId, ct);
            read.Status.Should().Be(HttpStatusCode.NotFound, "{0} reads the order: {1}", outsider.Name, read);

            var targets = await orders.TargetsAsync(outsider, orderId, ct);
            targets.Status.Should().Be(HttpStatusCode.NotFound, targets.ToString());
            targets.ProblemCode.Should().Be("orders.not-found");

            var act = await orders.ActAsync(outsider, orderId, "Dispatch", "Pending", ct);
            act.Status.Should().Be(HttpStatusCode.NotFound, "{0} transitions the order: {1}", outsider.Name, act);

            var attach = await orders.ApplySelectionAsync(outsider, orderId, [pole], ct);
            attach.Status.Should().Be(HttpStatusCode.NotFound, "{0} attaches targets: {1}", outsider.Name, attach);

            var list = await orders.ListAsync(outsider, ct);
            list.Status.Should().Be(HttpStatusCode.OK);
            (list.Json as JsonArray ?? []).Select(o => o?["id"]?.GetValue<string>()).Should().NotContain(orderId);
        }

        (await orders.GetAsync(Cemar, orderId, ct)).Json!["status"]!.GetValue<string>()
            .Should().Be("Draft", "nothing an outsider tried changed the order");

        // The CEMAR silo's poles are not COELBA's to read, by id or by box.
        (await silo.GetAsync(Coelba, CemarDomain, pole, ct)).Status.Should().Be(HttpStatusCode.NotFound);
        var box = await Stack.Gateway.GetAsync(
            "api/geoassets/features/bounds?minLon=-44.35&minLat=-2.60&maxLon=-44.10&maxLat=-2.45",
            await Stack.KernelTokenAsync(Coelba, ct), ct, SiloFeatures.TenantHeader(CemarDomain));
        box.Status.Should().Be(HttpStatusCode.OK, box.ToString());
        box.Body.Should().NotContain("e2e-cemar-pole-").And.NotContain(pole);

        // The silo's ledger answers the order only for its own organization.
        var asCoelba = await new TargetLedger(Stack).UsagesAsync(CemarDomain, "neutral-operator", orderId, OidcPersonas.CoelbaOrganizationId, ct);
        asCoelba.Status.Should().Be(HttpStatusCode.NotFound, asCoelba.ToString());
        asCoelba.ProblemCode.Should().Be("orders.not-found");
    }

    [E2EFact]
    public async Task An_order_on_a_silo_is_created_only_by_its_owner_and_only_on_a_silo_the_host_serves()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = cts.Token;
        var orders = new NeutralOperatorOrders(Stack);

        var notOwned = await orders.CreateAsync(Coelba, Guid.NewGuid().ToString("D"), CemarDomain, ct);
        notOwned.Status.Should().Be(HttpStatusCode.Forbidden, notOwned.ToString());
        notOwned.ProblemCode.Should().Be("orders.source-not-owned");
        notOwned.Json!["sourceTenantDomain"]!.GetValue<string>().Should().Be(CemarDomain);

        var unsupported = await orders.CreateAsync(Coelba, Guid.NewGuid().ToString("D"), "unknown.local", ct);
        unsupported.Status.Should().Be(HttpStatusCode.UnprocessableEntity, unsupported.ToString());
        unsupported.ProblemCode.Should().Be("orders.source-unsupported");

        var invalid = await orders.CreateAsync(Coelba, Guid.NewGuid().ToString("D"), "not a host!", ct);
        invalid.Status.Should().Be(HttpStatusCode.BadRequest, invalid.ToString());
        invalid.ProblemCode.Should().Be("orders.source-invalid");

        // The same caller on its own silo is accepted: the refusals above are about the source, not the caller.
        var own = Guid.NewGuid().ToString("D");
        var created = await orders.CreateAsync(Coelba, own, OidcPersonas.CoelbaTenantDomain, ct);
        created.Status.Should().Be(HttpStatusCode.Created, created.ToString());
        (await orders.GetAsync(Coelba, own, ct)).Json!["sourceTenantDomain"]!.GetValue<string>().Should().Be(OidcPersonas.CoelbaTenantDomain);
    }
}
