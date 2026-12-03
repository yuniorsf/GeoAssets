using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.NeutralOperator.Application.Occupancy.Saga;
using GeoAssets.NeutralOperator.Modules.Occupancy;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using GeoAssets.Observability.Integration.Tests.Hosts;
using GeoAssets.Testing.Telemetry;
using GeoAssets.Workflow.TestKit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace GeoAssets.Observability.Integration.Tests.Metrics;

/// <summary>
/// XD01-530: the approval saga's instruments (XD01-383, XD01-392) as the real NeutralOperator host's meter provider exports
/// them, over its own PostgreSQL store. A saga staged an hour ago is found by the host's timeout sweeper (counted once, the
/// backlog gauges set); the kernel's rejection of its batch reverts it — through the host's decorated saga service — and its
/// one pole, which a later change had removed, stays unrestored: a compensation conflict. Each name, unit, tag set and value is
/// asserted, and each name the alert rules (<c>deploy/otel/alerts/saga-apply-alerts.yaml</c>) query is found there.
/// No broker: the reply is handed to the saga service as its consumer would.
/// </summary>
[Trait("Category", "Integration")]
[Trait("SubCategory", "Observability")]
public sealed class SagaApplyMetricsTests
{
    private const string Timeouts = "geoassets.saga.apply.timeouts";
    private const string Outcomes = "geoassets.saga.apply.outcomes";
    private const string CompensationConflicts = "geoassets.saga.apply.compensation_conflicts";
    private const string Duration = "geoassets.saga.apply.duration";
    private const string Pending = "geoassets.saga.apply.pending";
    private const string OldestPendingAge = "geoassets.saga.apply.oldest_pending_age";
    private const string OrderType = "shared-use-pole-work";

    private static readonly Guid Organization = TestIdentities.OwnerOrganization;
    private static readonly TimeSpan Age = TimeSpan.FromHours(1);

    [Fact]
    public async Task ATimedOutSagaRevertedWithAnUnrestoredPole_IsCountedByTheSweeperTheOutcomeAndTheCompensationConflict()
    {
        await using var host = await NeutralOperatorTelemetryHost.StartWithFakeKernelAsync(
            new FakeKernel(TestIdentities.ByToken),
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Saga:EnableSweeper"] = "false", // the test sweeps, once at a time
                ["Saga:ApplyTimeout"] = "00:15:00",
            },
            services => services.AddScoped<ITenantContext>(_ => new FixedTenantContext(Organization)));
        var sweeper = host.Services.GetServices<IHostedService>().OfType<OccupancyApplySagaSweeper>().Single();
        var saga = await BeginStaleSagaAsync(host.Services);

        (await sweeper.SweepOnceAsync(CancellationToken.None)).Should().Be(1);

        TelemetryCapture.Flush(host.Services);
        var telemetry = host.Telemetry;
        Reading(telemetry, Timeouts, "{sagas}").Should().BeEquivalentTo([(string.Empty, 1d)]);
        Reading(telemetry, Pending, "{sagas}").Should().BeEquivalentTo([(string.Empty, 1d)]);
        var oldest = Reading(telemetry, OldestPendingAge, "s").Should().ContainSingle().Subject;
        oldest.Tags.Should().BeEmpty();
        oldest.Value.Should().BeInRange(Age.TotalSeconds, Age.TotalSeconds + 300);

        var result = await RejectAsync(host.Services, saga);

        result.Outcome.Should().Be(OccupancyApplySagaOutcome.Reverted);
        result.Saga!.UnrestoredFeatureIds.Should().Equal("pole-1");
        (await sweeper.SweepOnceAsync(CancellationToken.None)).Should().Be(0, "a reverted saga is no longer pending");

        TelemetryCapture.Flush(host.Services);
        Reading(telemetry, Outcomes, "{sagas}").Should().BeEquivalentTo([("outcome=reverted", 1d)]);
        Reading(telemetry, CompensationConflicts, "{sagas}").Should().BeEquivalentTo([($"order.type={OrderType}", 1d)]);
        var duration = telemetry.Readings(Duration).Should().ContainSingle().Subject;
        telemetry.Latest(Duration)!.Unit.Should().Be("s");
        duration.TagPairs.Should().Equal("outcome=reverted");
        duration.Count.Should().Be(1);
        duration.Value.Should().BeInRange(Age.TotalSeconds, Age.TotalSeconds + 300);
        Reading(telemetry, Timeouts, "{sagas}").Should().BeEquivalentTo([(string.Empty, 1d)], "each saga is counted once");
        Reading(telemetry, Pending, "{sagas}").Should().BeEquivalentTo([(string.Empty, 0d)]);
        Reading(telemetry, OldestPendingAge, "s").Should().BeEquivalentTo([(string.Empty, 0d)]);

        var alertRules = MetricContract.RepositoryFile("deploy/otel/alerts/saga-apply-alerts.yaml");
        foreach (var name in new[] { Timeouts, Outcomes, CompensationConflicts, OldestPendingAge })
            alertRules.Should().Contain(MetricContract.PrometheusName(telemetry.Latest(name)!), "the alert rules query {0}", name);
        alertRules.Should().Contain("sum by (order_type)", "the conflicts are alerted on by their order.type tag");
    }

    /// <summary>A saga of one pole staged <see cref="Age"/> ago, through the host's own store; no occupancy is on file for the pole.</summary>
    private static async Task<OccupancyApplySaga> BeginStaleSagaAsync(IServiceProvider services)
    {
        var staged = TimeProvider.System.GetUtcNow() - Age;
        var orderId = $"ord-{Guid.NewGuid():N}";
        var batch = AssetMutationBatchRequestedEvent.Create(
            "default", Organization, "neutral-operator", "approver-1", [], TimeProvider.System,
            batchId: Guid.NewGuid(), sourceOrderId: orderId, sourceOrderTypeId: OrderType, sourceVerticalId: OccupancyApplySagaService.VerticalId);
        var saga = new OccupancyApplySaga
        {
            BatchId = batch.BatchId,
            Attempt = 1,
            OrderId = orderId,
            OrderTypeId = OrderType,
            OrganizationId = Organization,
            PreviousStatus = "Completed",
            ApprovedStatus = "Approved",
            RequestedBy = "approver-1",
            RequestedAt = staged,
            LastRequestedAt = staged,
            State = OccupancyApplySagaState.Pending,
            Batch = batch,
        };

        await using var scope = services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IOccupancyApplySagaStore>();
        (await store.BeginAsync(saga, [new OccupancyApplySagaPole("pole-1", 0, 1, [])], [], CancellationToken.None)).Should().BeTrue();
        return saga;
    }

    /// <summary>The kernel's rejection of the saga's batch, handed to the host's saga service as its reply consumer hands it.</summary>
    private static async Task<OccupancyApplySagaResult> RejectAsync(IServiceProvider services, OccupancyApplySaga saga)
    {
        await using var scope = services.CreateAsyncScope();
        var sagas = scope.ServiceProvider.GetRequiredService<IOccupancyApplySagaService>();
        var rejected = AssetMutationBatchRejectedEvent.For(saga.Batch, "feature-not-found", "Pole pole-1 is not in the catalog.", ["pole-1"], TimeProvider.System);
        return await sagas.HandleRejectedAsync(rejected, new IntegrationMessageContextBuilder().WithMessageId(Guid.NewGuid()).Build(), CancellationToken.None);
    }

    /// <summary>The instrument's points as (tags, value), after checking its unit.</summary>
    private static IReadOnlyList<(string Tags, double Value)> Reading(TelemetryCapture telemetry, string name, string unit)
    {
        var metric = telemetry.Latest(name);
        metric.Should().NotBeNull("{0} is exported by the host's pipeline", name);
        metric!.Unit.Should().Be(unit, "the unit of {0}", name);
        metric.MeterName.Should().Be("GeoAssets");
        return [.. telemetry.Readings(name).Select(r => (string.Join(',', r.TagPairs), r.Value))];
    }
}
