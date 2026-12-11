using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Workflow.Orders;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GeoAssets.Workflow.Tests.FieldWork;

public class FieldWorkOrderTransitionerTests
{
    private sealed class FakeGuard(bool canArrive = true, bool canStartWork = true, bool canComplete = true) : IFieldWorkTransitionGuard
    {
        public Task<bool> CanArriveAsync(IServiceOrder order, GeoPoint devicePoint, CancellationToken ct = default) => Task.FromResult(canArrive);
        public Task<bool> CanStartWorkAsync(IServiceOrder order, CancellationToken ct = default) => Task.FromResult(canStartWork);
        public Task<bool> CanCompleteAsync(IServiceOrder order, CancellationToken ct = default) => Task.FromResult(canComplete);
    }

    private static readonly OrderType FieldWorkOrderType =
        FieldWorkWorkflowGraph.BuildOrderType("field-work", "Field Work Order");

    private static readonly GeoPoint SomeDevicePoint = new(-46.633, -23.55);

    [Fact]
    public async Task TransitionAsync_NoGuardSupplied_DefaultsToAlwaysAllowing()
    {
        var order = new ServiceOrder { Status = FieldWorkStatus.EnRoute };

        await FieldWorkOrderTransitioner.TransitionAsync(order, FieldWorkStatus.OnSite, TimeProvider.System, FieldWorkOrderType, devicePoint: SomeDevicePoint);

        order.Status.Should().Be(FieldWorkStatus.OnSite);
    }

    [Fact]
    public Task TransitionAsync_EnRouteToOnSite_NoDevicePointSupplied_ThrowsArgumentException()
    {
        var order = new ServiceOrder { Status = FieldWorkStatus.EnRoute };

        var act = () => FieldWorkOrderTransitioner.TransitionAsync(order, FieldWorkStatus.OnSite, TimeProvider.System, FieldWorkOrderType);

        return act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task TransitionAsync_EnRouteToOnSite_GuardRejectsArrival_ThrowsInvalidServiceOrderTransitionException()
    {
        var order = new ServiceOrder { Status = FieldWorkStatus.EnRoute };
        var guard = new FakeGuard(canArrive: false);

        var act = () => FieldWorkOrderTransitioner.TransitionAsync(order, FieldWorkStatus.OnSite, TimeProvider.System, FieldWorkOrderType, guard, SomeDevicePoint);

        await act.Should().ThrowAsync<InvalidServiceOrderTransitionException>();
        order.Status.Should().Be(FieldWorkStatus.EnRoute, "a rejected transition must never mutate the order");
    }

    [Fact]
    public Task TransitionAsync_OnSiteToInProgress_GuardRejectsStartWork_ThrowsInvalidServiceOrderTransitionException()
    {
        var order = new ServiceOrder { Status = FieldWorkStatus.OnSite };
        var guard = new FakeGuard(canStartWork: false);

        var act = () => FieldWorkOrderTransitioner.TransitionAsync(order, FieldWorkStatus.InProgress, TimeProvider.System, FieldWorkOrderType, guard);

        return act.Should().ThrowAsync<InvalidServiceOrderTransitionException>();
    }

    [Fact]
    public async Task TransitionAsync_OnSiteToInProgress_GuardAllowsStartWork_Succeeds()
    {
        var order = new ServiceOrder { Status = FieldWorkStatus.OnSite };
        var guard = new FakeGuard(canStartWork: true);

        await FieldWorkOrderTransitioner.TransitionAsync(order, FieldWorkStatus.InProgress, TimeProvider.System, FieldWorkOrderType, guard);

        order.Status.Should().Be(FieldWorkStatus.InProgress);
    }

    [Fact]
    public Task TransitionAsync_InProgressToCompleted_GuardRejectsCompletion_ThrowsInvalidServiceOrderTransitionException()
    {
        var order = new ServiceOrder { Status = FieldWorkStatus.InProgress };
        var guard = new FakeGuard(canComplete: false);

        var act = () => FieldWorkOrderTransitioner.TransitionAsync(order, FieldWorkStatus.Completed, TimeProvider.System, FieldWorkOrderType, guard);

        return act.Should().ThrowAsync<InvalidServiceOrderTransitionException>();
    }

    [Fact]
    public async Task TransitionAsync_InProgressToCompleted_GuardAllowsCompletion_Succeeds()
    {
        var order = new ServiceOrder { Status = FieldWorkStatus.InProgress };
        var guard = new FakeGuard(canComplete: true);

        await FieldWorkOrderTransitioner.TransitionAsync(order, FieldWorkStatus.Completed, TimeProvider.System, FieldWorkOrderType, guard);

        order.Status.Should().Be(FieldWorkStatus.Completed);
    }

    [Fact]
    public async Task TransitionAsync_UnguardedEdge_IgnoresARejectingGuardAndNeedsNoDevicePoint()
    {
        // A guard that rejects CanArrive/CanStartWork must never affect edges it doesn't own —
        // e.g. Draft -> Pending has nothing to do with arrival or starting work.
        var order = new ServiceOrder { Status = FieldWorkStatus.Draft };
        var guard = new FakeGuard(canArrive: false, canStartWork: false);

        await FieldWorkOrderTransitioner.TransitionAsync(order, FieldWorkStatus.Pending, TimeProvider.System, FieldWorkOrderType, guard);

        order.Status.Should().Be(FieldWorkStatus.Pending);
    }

    [Fact]
    public Task TransitionAsync_StructurallyIllegalEdge_ThrowsRegardlessOfGuard()
    {
        var order = new ServiceOrder { Status = FieldWorkStatus.Draft };
        var guard = new FakeGuard();

        var act = () => FieldWorkOrderTransitioner.TransitionAsync(order, FieldWorkStatus.Completed, TimeProvider.System, FieldWorkOrderType, guard);

        return act.Should().ThrowAsync<InvalidServiceOrderTransitionException>();
    }

    [Fact]
    public async Task NullFieldWorkTransitionGuard_AllowsAllThreeGuardedTransitions()
    {
        var order = new ServiceOrder();
        var guard = NullFieldWorkTransitionGuard.Instance;

        (await guard.CanArriveAsync(order, SomeDevicePoint)).Should().BeTrue();
        (await guard.CanStartWorkAsync(order)).Should().BeTrue();
        (await guard.CanCompleteAsync(order)).Should().BeTrue();
    }

    // ── XD01-640: CompletedAt is when the crew finished the work ─────────────────────────────

    private static readonly DateTimeOffset CompletedTime = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task TransitionAsync_ToCompleted_StampsCompletedAtFromTheTimeProvider()
    {
        var clock = new FakeTimeProvider(CompletedTime);
        var order = new ServiceOrder { Status = FieldWorkStatus.InProgress };

        await FieldWorkOrderTransitioner.TransitionAsync(order, FieldWorkStatus.Completed, clock, FieldWorkOrderType);

        order.CompletedAt.Should().Be(CompletedTime.UtcDateTime);
    }

    [Theory]
    [InlineData(FieldWorkStatus.Inspected)]
    [InlineData(FieldWorkStatus.ConflictReview)]
    public void Apply_AfterCompleted_KeepsTheCompletionTime(string laterStatus)
    {
        var clock = new FakeTimeProvider(CompletedTime);
        var order = new ServiceOrder { Status = FieldWorkStatus.InProgress };
        FieldWorkOrderTransitioner.Apply(order, FieldWorkStatus.Completed, clock, FieldWorkOrderType);

        clock.Advance(TimeSpan.FromDays(2));
        FieldWorkOrderTransitioner.Apply(order, laterStatus, clock, FieldWorkOrderType);

        order.Status.Should().Be(laterStatus);
        order.CompletedAt.Should().Be(CompletedTime.UtcDateTime, "the sign-off or review must not move when the work was completed");
    }

    [Fact]
    public void Apply_ToInspected_OfAnOrderWithoutACompletionTime_StampsTheSignOffTime()
    {
        var clock = new FakeTimeProvider(CompletedTime);
        var order = new ServiceOrder { Status = FieldWorkStatus.Completed };

        FieldWorkOrderTransitioner.Apply(order, FieldWorkStatus.Inspected, clock, FieldWorkOrderType);

        order.CompletedAt.Should().Be(CompletedTime.UtcDateTime, "an order completed before XD01-640 keeps the old meaning");
    }

    [Fact]
    public void Apply_ARejectedReviewBackToPending_ClearsTheCompletionTime()
    {
        var order = new ServiceOrder { Status = FieldWorkStatus.ConflictReview, CompletedAt = CompletedTime.UtcDateTime };

        ThreeWayConflictReconciler.Adjudicate(order, approve: false, new FakeTimeProvider(CompletedTime.AddDays(1)), FieldWorkOrderType);

        order.Status.Should().Be(FieldWorkStatus.Pending);
        order.CompletedAt.Should().BeNull("the work has to be done again");
    }

    [Fact]
    public void Apply_SameState_KeepsTheCompletionTime()
    {
        var order = new ServiceOrder { Status = FieldWorkStatus.Completed, CompletedAt = CompletedTime.UtcDateTime };

        FieldWorkOrderTransitioner.Apply(order, FieldWorkStatus.Completed, new FakeTimeProvider(CompletedTime.AddHours(3)), FieldWorkOrderType);

        order.CompletedAt.Should().Be(CompletedTime.UtcDateTime);
    }

    [Fact]
    public void Apply_BeforeCompletion_LeavesNoCompletionTime()
    {
        var order = new ServiceOrder { Status = FieldWorkStatus.Dispatched };

        FieldWorkOrderTransitioner.Apply(order, FieldWorkStatus.EnRoute, new FakeTimeProvider(CompletedTime), FieldWorkOrderType);

        order.CompletedAt.Should().BeNull();
    }
}
