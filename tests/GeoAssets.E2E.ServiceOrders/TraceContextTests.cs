using System.Net;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.E2E.ServiceOrders.Infrastructure;
using GeoAssets.Testing.Oidc;

namespace GeoAssets.E2E.ServiceOrders;

/// <summary>
/// Scenario 6 (strategy §4, assertion 5): a W3C <c>traceparent</c> the client sends on the create and attach calls of a silo
/// order is continued by every hop — the gateway, NeutralOperator.Server, the kernel it asks for the caller's identity, the
/// gateway again and the CEMAR silo whose ledger reserves — and onto the broker, in the header of the event the silo's
/// outbox publishes for the reservation.
/// </summary>
[Trait("Category", "E2E")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class TraceContextTests
{
    private static readonly TimeSpan IngestTimeout = TimeSpan.FromSeconds(90);
    private static readonly OidcPersona Operator = OidcPersonas.CemarOperator;
    private const string CemarDomain = OidcPersonas.CemarTenantDomain;

    private static E2EStack Stack => E2EStack.Instance;

    [E2EFact]
    public async Task The_client_trace_reaches_the_broker_through_the_silo_reservation()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = cts.Token;
        var (orderId, trace) = await CreateAndAttachUnderTraceAsync(ct);
        var topic = new WorkflowTopic(Stack.Compose);

        var reserved = await Poll.UntilAsync(
            "the reservation's event on the topic", IngestTimeout,
            async token => (await topic.ReadAsync(token)).FirstOrDefault(r =>
                string.Equals(r.MessageType, IntegrationEventTypes.TargetsReservedV1, StringComparison.Ordinal)
                && r.Headers.TryGetValue("traceparent", out var parent) && parent.Contains(trace.TraceId, StringComparison.Ordinal)),
            describe: null, ct);

        reserved.Headers["traceparent"].Should().StartWith($"00-{trace.TraceId}-", "the silo's outbox carries the client's trace ({0})", orderId);
    }

    [ObservabilityFact]
    public async Task The_client_trace_has_spans_from_every_hop_in_Tempo()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = cts.Token;
        var (_, trace) = await CreateAndAttachUnderTraceAsync(ct);
        string[] hops = ["geoassets-gateway", "geoassets-neutral-operator-server", "geoassets-server", "geoassets-server-cemar"];
        IReadOnlySet<string>? last = null;

        var services = await Poll.UntilAsync(
            $"trace {trace.TraceId} in Tempo with spans of {string.Join(", ", hops)}", IngestTimeout,
            async token =>
            {
                last = await trace.ServicesInTempoAsync(Stack.Compose, token);
                return last is not null && hops.All(last.Contains) ? last : null;
            },
            () => last is null ? "no trace" : string.Join(", ", last),
            ct);

        services.Should().Contain(hops);
    }

    /// <summary>Creates a CEMAR silo order and attaches a fresh pole, both requests children of one client trace.</summary>
    private static async Task<(string OrderId, TraceContext Trace)> CreateAndAttachUnderTraceAsync(CancellationToken ct)
    {
        var orders = new NeutralOperatorOrders(Stack);
        var pole = (await new SiloFeatures(Stack).CreatePolesAsync(Operator, CemarDomain, 1, ct))[0];
        var trace = TraceContext.New();
        var orderId = Guid.NewGuid().ToString("D");

        (await orders.CreateAsync(Operator, orderId, CemarDomain, ct, trace.Header())).Status.Should().Be(HttpStatusCode.Created);
        var attach = await orders.ApplySelectionAsync(Operator, orderId, [pole], ct, trace.NextSpan().Header());
        attach.Status.Should().Be(HttpStatusCode.OK, attach.ToString());
        return (orderId, trace);
    }
}
