using FluentAssertions;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>XD01-651: the device's queued field-work actions are replayed through the guarded route on sync.</summary>
public sealed class FieldWorkActionReplayerTests
{
    private readonly InMemoryServiceOrderStore _orders = new();
    private readonly InMemoryFieldWorkActionQueue _actions = new();
    private readonly ScriptedTransitionClient _server = new();
    private readonly PullableSyncClient _sync = new();
    private readonly FieldWorkActionReplayer _replayer;

    public FieldWorkActionReplayerTests() => _replayer = new FieldWorkActionReplayer(_actions, _server, _orders, _sync);

    private async Task PulledAsync(string orderId, byte rowVersion)
    {
        var order = new ServiceOrder { Id = orderId, Title = orderId, OrderTypeId = FieldWorkOrderTypes.FieldWorkId, Status = FieldWorkStatus.Dispatched, RowVersion = [rowVersion] };
        await _orders.UpsertAsync(order);
        await _orders.SaveBaseSnapshotAsync(order);
    }

    private async Task<LocalFieldWorkAction> QueueAsync(string orderId, string from, string to, double? lon = null, double? lat = null)
    {
        var action = new LocalFieldWorkAction(
            Guid.NewGuid(), await _actions.NextSequenceNumberAsync(), orderId, from, to,
            new Dictionary<string, string>(StringComparer.Ordinal), lon, lat, new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc));
        await _actions.EnqueueAsync(action);
        return action;
    }

    [Fact]
    public async Task AnOrderWorkedOffline_IsReplayedInOrder_WithChainedRowVersions_AndItsActionIdsAsKeys()
    {
        await PulledAsync("fw-1", 7);
        var depart = await QueueAsync("fw-1", FieldWorkStatus.Dispatched, FieldWorkStatus.EnRoute);
        var arrive = await QueueAsync("fw-1", FieldWorkStatus.EnRoute, FieldWorkStatus.OnSite, -46.6, -23.5);
        var start = await QueueAsync("fw-1", FieldWorkStatus.OnSite, FieldWorkStatus.InProgress);
        var complete = await QueueAsync("fw-1", FieldWorkStatus.InProgress, FieldWorkStatus.Completed);

        var replay = await _replayer.ReplayAsync();

        replay.Should().BeEquivalentTo(new FieldWorkActionReplay(4, 0, []));
        _server.Calls.Select(c => c.NewStatus).Should().Equal(FieldWorkStatus.EnRoute, FieldWorkStatus.OnSite, FieldWorkStatus.InProgress, FieldWorkStatus.Completed);
        _server.Calls.Select(c => c.IdempotencyKey).Should().Equal(depart.Id.ToString("D"), arrive.Id.ToString("D"), start.Id.ToString("D"), complete.Id.ToString("D"));
        _server.Calls.Select(c => c.RowVersion[0]).Should().Equal(7, 101, 102, 103);
        _server.Calls[1].Should().Match<ScriptedTransitionClient.Call>(c => c.Longitude == -46.6 && c.Latitude == -23.5);
        (await _actions.GetPendingInOrderAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ASecondReplay_SendsNothing()
    {
        await PulledAsync("fw-1", 7);
        await QueueAsync("fw-1", FieldWorkStatus.Dispatched, FieldWorkStatus.EnRoute);
        await _replayer.ReplayAsync();

        var again = await _replayer.ReplayAsync();

        again.Should().BeEquivalentTo(new FieldWorkActionReplay(0, 0, []));
        _server.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task ARefusal_StopsThatOrdersLaterActions_KeepsThemQueued_AndOtherOrdersGoOn()
    {
        await PulledAsync("fw-1", 7);
        await PulledAsync("fw-2", 9);
        await QueueAsync("fw-1", FieldWorkStatus.Dispatched, FieldWorkStatus.EnRoute);
        var arrive = await QueueAsync("fw-1", FieldWorkStatus.EnRoute, FieldWorkStatus.OnSite, -46.6, -23.5);
        var start = await QueueAsync("fw-1", FieldWorkStatus.OnSite, FieldWorkStatus.InProgress);
        await QueueAsync("fw-2", FieldWorkStatus.Dispatched, FieldWorkStatus.EnRoute);
        _server.Answer = c => string.Equals(c.NewStatus, FieldWorkStatus.OnSite, StringComparison.Ordinal) ? FieldWorkTransitionOutcome.Rejected("Outside the geofence.") : null;

        var replay = await _replayer.ReplayAsync();

        replay.Applied.Should().Be(2);
        replay.Failed.Should().Be(1);
        replay.Errors.Should().ContainSingle().Which.Should().Contain("fw-1").And.Contain("Outside the geofence.");
        _server.Calls.Select(c => (c.OrderId, c.NewStatus)).Should().Equal(
            ("fw-1", FieldWorkStatus.EnRoute), ("fw-1", FieldWorkStatus.OnSite), ("fw-2", FieldWorkStatus.EnRoute));
        var pending = await _actions.GetPendingInOrderAsync();
        pending.Select(a => a.Id).Should().Equal(arrive.Id, start.Id);
        pending[0].Should().Match<LocalFieldWorkAction>(a => a.AttemptCount == 1 && a.LastError == "Outside the geofence.");
        pending[1].AttemptCount.Should().Be(0, "an action after a refused one is not sent");
    }

    [Fact]
    public async Task AConflict_IsRetriedOnce_WithTheOrdersCurrentRowVersion()
    {
        await PulledAsync("fw-1", 7);
        await QueueAsync("fw-1", FieldWorkStatus.Dispatched, FieldWorkStatus.EnRoute);
        _sync.Changed.Add(new ServiceOrder { Id = "fw-1", OrderTypeId = FieldWorkOrderTypes.FieldWorkId, Status = FieldWorkStatus.Dispatched, RowVersion = [42] });
        _server.Answer = c => c.RowVersion[0] == 7 ? FieldWorkTransitionOutcome.Rejected("Modified by another writer.") with { Conflict = true } : null;

        var replay = await _replayer.ReplayAsync();

        replay.Applied.Should().Be(1);
        _server.Calls.Select(c => c.RowVersion[0]).Should().Equal(7, 42);
    }

    [Fact]
    public async Task ADuplicateAnswer_CountsAsApplied()
    {
        await PulledAsync("fw-1", 7);
        await QueueAsync("fw-1", FieldWorkStatus.Dispatched, FieldWorkStatus.EnRoute);
        _server.Answer = c => FieldWorkTransitionOutcome.Success(c.NewStatus, [50]) with { Duplicate = true };

        (await _replayer.ReplayAsync()).Applied.Should().Be(1);
        (await _actions.GetPendingInOrderAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ANetworkFailure_Throws_AndLeavesEveryActionQueued()
    {
        await PulledAsync("fw-1", 7);
        await QueueAsync("fw-1", FieldWorkStatus.Dispatched, FieldWorkStatus.EnRoute);
        _server.Failure = new HttpRequestException("No route to host");

        var replay = () => _replayer.ReplayAsync();

        await replay.Should().ThrowAsync<HttpRequestException>();
        (await _actions.GetPendingInOrderAsync()).Should().ContainSingle().Which.AttemptCount.Should().Be(0);
    }

    [Fact]
    public async Task TheSyncGateway_ReplaysFirst_AndItsPullLeavesAnOrderWithQueuedActionsAsItIsOnTheDevice()
    {
        await PulledAsync("fw-1", 7);
        var local = (await _orders.GetAsync("fw-1"))!;
        local.Status = FieldWorkStatus.OnSite;
        await _orders.UpsertAsync(local);
        await QueueAsync("fw-1", FieldWorkStatus.Dispatched, FieldWorkStatus.EnRoute);
        await QueueAsync("fw-1", FieldWorkStatus.EnRoute, FieldWorkStatus.OnSite);
        _server.Answer = c => string.Equals(c.NewStatus, FieldWorkStatus.OnSite, StringComparison.Ordinal) ? FieldWorkTransitionOutcome.Rejected("Outside the geofence.") : null;
        _sync.Changed.Add(new ServiceOrder { Id = "fw-1", OrderTypeId = FieldWorkOrderTypes.FieldWorkId, Status = FieldWorkStatus.EnRoute, RowVersion = [101] });
        var gateway = new MauiSyncGateway(_orders, new InMemoryActionOutbox(), new InMemorySyncCursorStore(), _sync, TimeProvider.System, _replayer);

        var result = await gateway.SyncAsync();

        result.ActionsApplied.Should().Be(1);
        result.ActionsFailed.Should().Be(1);
        result.Errors.Should().ContainSingle();
        (await _orders.GetAsync("fw-1"))!.Status.Should().Be(FieldWorkStatus.OnSite, "the refused arrival's work stays on the device");
        (await _orders.GetBaseSnapshotAsync("fw-1"))!.Status.Should().Be(FieldWorkStatus.EnRoute, "the server's version is the new base");
    }

    /// <summary>A sync client whose pull answers <see cref="Changed"/>.</summary>
    private sealed class PullableSyncClient : IFieldServiceSyncClient
    {
        public List<ServiceOrder> Changed { get; } = [];

        public Task<IReadOnlyList<ServiceOrder>> PullSinceAsync(DateTime sinceUtc, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ServiceOrder>>([.. Changed]);

        public Task<IReadOnlyList<RemoteSyncPushResult>> PushAsync(IReadOnlyList<PushServiceOrderItem> items, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RemoteSyncPushResult>>([]);
    }
}
