using System.Net;
using System.Text.Json.Nodes;
using GeoAssets.E2E.ServiceOrders.Infrastructure;
using GeoAssets.Testing.Oidc;

namespace GeoAssets.E2E.ServiceOrders;

/// <summary>
/// Scenario 3 (strategy §4, assertion 3): reservations of one pole racing each other on a silo's ledger, which serializes them
/// under <c>pg_advisory_xact_lock(hashtext(feature))</c> and re-checks exclusivity under the lock. Each race is repeated, on a
/// fresh pole each time, so it is a real race and not one lucky interleaving.
/// <list type="bullet">
///   <item>NeutralOperator's pole work declares <c>WarnOnOverlap</c>: two orders may hold one pole (shared use), each exactly
///   once — no duplicated row however the requests interleave — and a later order sees the overlap as a warning.</item>
///   <item>No vertical in the product declares <c>BlockOnOverlap</c>, so the exclusive case is driven as a second vertical
///   would drive it: a probe vertical publishes a blocking order type to the CEMAR silo's registry (as
///   <c>GeoAssets.ServiceCaller</c>, like any vertical host) and reserves through the silo's ledger route — exactly one of
///   two racing reservations wins, the other is the documented <c>409 targets.conflict</c> naming the winner.</item>
/// </list>
/// </summary>
[Trait("Category", "E2E")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class LedgerExclusivityTests
{
    private const int Rounds = 6;
    private const string ProbeVertical = "e2e-ledger-probe";
    private const string ProbeOrderType = "e2e-exclusive-pole-work";

    private static readonly OidcPersona Operator = OidcPersonas.CemarOperator;
    private static readonly Guid Cemar = OidcPersonas.CemarOrganizationId;
    private const string CemarDomain = OidcPersonas.CemarTenantDomain;

    private static E2EStack Stack => E2EStack.Instance;

    [E2EFact]
    public async Task Two_pole_work_orders_racing_for_one_pole_each_hold_it_exactly_once()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = cts.Token;
        var orders = new NeutralOperatorOrders(Stack);
        var poles = await new SiloFeatures(Stack).CreatePolesAsync(Operator, CemarDomain, Rounds, ct);

        foreach (var pole in poles)
        {
            var (first, second) = (Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"));
            (await orders.CreateAsync(Operator, first, CemarDomain, ct)).Status.Should().Be(HttpStatusCode.Created);
            (await orders.CreateAsync(Operator, second, CemarDomain, ct)).Status.Should().Be(HttpStatusCode.Created);

            var results = await Task.WhenAll(
                orders.ApplySelectionAsync(Operator, first, [pole], ct),
                orders.ApplySelectionAsync(Operator, second, [pole], ct));

            results.Should().AllSatisfy(r => r.Status.Should().Be(HttpStatusCode.OK, r.ToString()));
            results.Select(r => r.Json!["added"]!.GetValue<int>()).Should().Equal([1, 1], "each order reserves the shared pole once");
            (await LedgerTable.OpenHoldersAsync(Stack.Compose, "geoassets_cemar", pole, ct))
                .Should().BeEquivalentTo([("neutral-operator", first), ("neutral-operator", second)], "one open row per order, never two");

            // The overlap is what WarnOnOverlap reports to the next order that looks at the pole.
            var third = Guid.NewGuid().ToString("D");
            (await orders.CreateAsync(Operator, third, CemarDomain, ct)).Status.Should().Be(HttpStatusCode.Created);
            var preview = await orders.ApplySelectionAsync(Operator, third, [pole], ct, preview: true);
            preview.Status.Should().Be(HttpStatusCode.OK, preview.ToString());
            preview.Json!["warningCount"]!.GetValue<int>().Should().Be(1, preview.ToString());
        }
    }

    [E2EFact]
    public async Task Concurrent_applies_of_one_order_reserve_each_pole_once()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = cts.Token;
        var orders = new NeutralOperatorOrders(Stack);

        for (var round = 0; round < Rounds / 2; round++)
        {
            var (orderId, poles, results) = await RaceAppliesOfOneOrderAsync(orders, concurrency: 4, ct);

            // Whatever each racing request answered (see the known-defect test below), the reservation is whole and single.
            results.Should().Contain(r => r.Status == HttpStatusCode.OK, string.Join(" | ", results));
            (await LedgerTable.RowsAsync(Stack.Compose, "geoassets_cemar", orderId, ct)).Select(r => r.FeatureId)
                .Should().BeEquivalentTo(poles, "exactly one row per pole in the silo's ledger");
            (await orders.TargetsAsync(Operator, orderId, ct)).Json!["items"]!.AsArray()
                .Select(t => t!["featureId"]!.GetValue<string>()).Should().BeEquivalentTo(poles, "mirrored once each");
        }
    }

    [KnownDefectFact(ConcurrentMirrorDefect)]
    public async Task Concurrent_applies_of_one_order_never_fail_with_a_server_error()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = cts.Token;
        var orders = new NeutralOperatorOrders(Stack);

        for (var round = 0; round < 2 * Rounds; round++)
        {
            var (_, _, results) = await RaceAppliesOfOneOrderAsync(orders, concurrency: 8, ct);

            // A racing apply either succeeds or is told the order changed meanwhile (409, retryable) — never a 500.
            results.Should().AllSatisfy(r => r.Status.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.Conflict], r.ToString()));
        }
    }

    public const string ConcurrentMirrorDefect =
        "LedgerOrderTargetSelectionService.MirrorAsync copies the ledger's target ids into NeutralOperator.Server's " +
        "ServiceOrderTargets with EFServiceOrderTargetRepository.AddRangeAsync, whose INSERT … ON CONFLICT (VerticalId, " +
        "ServiceOrderId, FeatureId) DO NOTHING does not absorb the primary-key conflict two racing mirrors of the same target " +
        "id raise: 500 (23505 duplicate key PK_ServiceOrderTargets) for concurrent applies of one order.";

    /// <summary><paramref name="concurrency"/> concurrent applies of the same two fresh poles to one new order.</summary>
    private static async Task<(string OrderId, IReadOnlyList<string> Poles, GatewayResponse[] Results)> RaceAppliesOfOneOrderAsync(
        NeutralOperatorOrders orders, int concurrency, CancellationToken ct)
    {
        var poles = await new SiloFeatures(Stack).CreatePolesAsync(Operator, CemarDomain, 2, ct);
        var orderId = Guid.NewGuid().ToString("D");
        (await orders.CreateAsync(Operator, orderId, CemarDomain, ct)).Status.Should().Be(HttpStatusCode.Created);

        var results = await Task.WhenAll(Enumerable.Range(0, concurrency).Select(_ => orders.ApplySelectionAsync(Operator, orderId, poles, ct)));
        return (orderId, poles, results);
    }

    [E2EFact]
    public async Task Blocking_reservations_racing_for_one_pole_on_a_silo_ledger_admit_exactly_one()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = cts.Token;
        var ledger = new TargetLedger(Stack);
        var published = await ledger.PublishAsync(CemarDomain, ProbeVertical, ProbeDescriptors(), ct);
        published.Status.Should().Be(HttpStatusCode.OK, published.ToString());

        var poles = await new SiloFeatures(Stack).CreatePolesAsync(Operator, CemarDomain, Rounds, ct);
        foreach (var pole in poles)
        {
            var contenders = new[] { Stack.NextName("probe-order"), Stack.NextName("probe-order") };
            var results = await Task.WhenAll(contenders.Select(order =>
                ledger.ReserveAsync(CemarDomain, ProbeVertical, order, Cemar, ProbeOrderType, [pole], ct)));

            results.Select(r => r.Status).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict], string.Join(" | ", results));
            var winner = contenders[Array.FindIndex(results, r => r.Status == HttpStatusCode.OK)];
            var loser = results.Single(r => r.Status == HttpStatusCode.Conflict);
            loser.ProblemCode.Should().Be("targets.conflict");
            loser.Json!["conflicts"]!.AsArray().Should().ContainSingle()
                .Which!["orderId"]!.GetValue<string>().Should().Be(winner, "the conflict names the order that holds the pole");

            (await LedgerTable.OpenHoldersAsync(Stack.Compose, "geoassets_cemar", pole, ct))
                .Should().Equal([(ProbeVertical, winner)], "exactly one open allocation of the pole");

            (await ledger.ReleaseAsync(CemarDomain, ProbeVertical, winner, Cemar, ct)).Status.Should().Be(HttpStatusCode.OK);
        }
    }

    /// <summary>The probe vertical's one order type: poles, blocking overlap.</summary>
    private static JsonArray ProbeDescriptors() =>
    [
        new JsonObject
        {
            ["verticalId"] = ProbeVertical,
            ["orderTypeId"] = ProbeOrderType,
            ["displayNameKey"] = "orderTypes.e2eExclusivePoleWork",
            ["apiBaseRoute"] = $"/api/v/{ProbeVertical}/workflow/service-orders",
            ["targetPolicy"] = new JsonObject
            {
                ["targetAssetTypeRoles"] = new JsonArray("occupiable-support"),
                ["exclusivity"] = 2, // OrderTargetExclusivity.BlockOnOverlap
            },
        },
    ];
}
