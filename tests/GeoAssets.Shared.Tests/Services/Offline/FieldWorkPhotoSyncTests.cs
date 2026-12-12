using FluentAssertions;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.Offline;

/// <summary>
/// XD01-652 through <see cref="MauiSyncGateway"/>: photos go up before the order's actions are replayed (which start from
/// the RowVersion the upload answered), the order's evidence key is fetched for offline signing, a waiting photo keeps the
/// device's copy of its order, and the uploaded photos leave the device once the order's actions all went through.
/// </summary>
public sealed class FieldWorkPhotoSyncTests
{
    private readonly List<string> _log = [];
    private readonly InMemoryServiceOrderStore _orders = new();
    private readonly InMemoryFieldWorkActionQueue _actions = new();
    private readonly InMemoryMediaStagingStore _staging = new();
    private readonly InMemoryPhotoFiles _files = new();
    private readonly InMemoryEvidenceKeyStore _keys = new();
    private readonly ScriptedTransitionClient _transitions = new();
    private readonly ScriptedPhotoClient _photos;
    private readonly PulledOrders _sync = new();
    private readonly MauiSyncGateway _gateway;

    public FieldWorkPhotoSyncTests()
    {
        _photos = new ScriptedPhotoClient(_log);
        _gateway = new MauiSyncGateway(
            _orders, new InMemoryActionOutbox(), new InMemorySyncCursorStore(), _sync, TimeProvider.System,
            new FieldWorkActionReplayer(_actions, new LoggingTransitions(_transitions, _log), _orders, _sync),
            new FieldWorkPhotoUploader(_staging, _files, _photos),
            new FieldWorkEvidenceKeyCache(_keys, _photos));
    }

    private sealed class LoggingTransitions(ScriptedTransitionClient inner, List<string> log) : IFieldWorkTransitionClient
    {
        public Task<FieldWorkTransitionOutcome> AttemptTransitionAsync(
            string serviceOrderId, string newStatus, byte[] rowVersion, IReadOnlyDictionary<string, string>? attributes = null,
            double? deviceLongitude = null, double? deviceLatitude = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            log.Add($"action {serviceOrderId} {newStatus}");
            return inner.AttemptTransitionAsync(serviceOrderId, newStatus, rowVersion, attributes, deviceLongitude, deviceLatitude, idempotencyKey, ct);
        }
    }

    private sealed class PulledOrders : IFieldServiceSyncClient
    {
        public List<ServiceOrder> Changed { get; } = [];

        public Task<IReadOnlyList<ServiceOrder>> PullSinceAsync(DateTime sinceUtc, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ServiceOrder>>([.. Changed]);

        public Task<IReadOnlyList<RemoteSyncPushResult>> PushAsync(IReadOnlyList<PushServiceOrderItem> items, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RemoteSyncPushResult>>([]);
    }

    private static ServiceOrder Order(string id, string status, byte rowVersion) =>
        new() { Id = id, Title = id, OrderTypeId = FieldWorkOrderTypes.FieldWorkId, Status = status, RowVersion = [rowVersion] };

    private async Task PulledAsync(ServiceOrder order)
    {
        await _orders.UpsertAsync(order);
        await _orders.SaveBaseSnapshotAsync(order);
    }

    private async Task<LocalMediaStagingEntry> PhotoAsync(string orderId, string stage)
    {
        var id = Guid.NewGuid();
        var entry = new LocalMediaStagingEntry(
            id, orderId, await _files.SaveAsync(id, [0xFF, 0xD8, 0xFF]), new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc), 0, false,
            stage, "US-EL-014");
        await _staging.StageAsync(entry);
        return entry;
    }

    private async Task QueueAsync(string orderId, string from, string to) =>
        await _actions.EnqueueAsync(new LocalFieldWorkAction(
            Guid.NewGuid(), await _actions.NextSequenceNumberAsync(), orderId, from, to,
            new Dictionary<string, string>(StringComparer.Ordinal), null, null, new DateTime(2026, 12, 11, 11, 0, 0, DateTimeKind.Utc)));

    [Fact]
    public async Task Photos_AreUploadedBeforeTheOrdersActions_WhichStartFromTheUploadsRowVersion()
    {
        await PulledAsync(Order("fw-1", FieldWorkStatus.InProgress, rowVersion: 7));
        await PhotoAsync("fw-1", "Before");
        await PhotoAsync("fw-1", "After");
        await QueueAsync("fw-1", FieldWorkStatus.InProgress, FieldWorkStatus.Completed);

        var result = await _gateway.SyncAsync();

        _log.Should().Equal("photo fw-1 Before", "photo fw-1 After", $"action fw-1 {FieldWorkStatus.Completed}");
        _transitions.Calls.Should().ContainSingle().Which.RowVersion.Should().Equal([202], "the order changed on the server with each upload");
        result.PhotosUploaded.Should().Be(2);
        result.ActionsApplied.Should().Be(1);
        _staging.All.Should().BeEmpty("the order's actions all went through, so its uploaded photos leave the device");
        _files.Paths.Should().BeEmpty();
    }

    [Fact]
    public async Task UploadedPhotos_OfAnOrderWhoseActionWasRefused_StayOnTheDevice()
    {
        await PulledAsync(Order("fw-1", FieldWorkStatus.InProgress, rowVersion: 7));
        var photo = await PhotoAsync("fw-1", "Before");
        await QueueAsync("fw-1", FieldWorkStatus.InProgress, FieldWorkStatus.Completed);
        _transitions.Answer = _ => FieldWorkTransitionOutcome.Rejected("photo evidence missing");

        await _gateway.SyncAsync();

        _staging.All.Should().ContainSingle().Which.Should().Match<LocalMediaStagingEntry>(e => e.Id == photo.Id && e.Uploaded);
        _files.Paths.Should().Contain(photo.LocalFilePath);
    }

    [Fact]
    public async Task APhotoStillWaiting_KeepsTheDevicesCopyOfItsOrder()
    {
        var local = Order("fw-1", FieldWorkStatus.InProgress, rowVersion: 7);
        local.Attributes["photoEvidenceStages"] = "[local]";
        await PulledAsync(local);
        await PhotoAsync("fw-1", "Before");
        _photos.Answer = _ => FieldWorkPhotoUploadOutcome.Failed("Service unavailable.", refused: false);
        _sync.Changed.Add(Order("fw-1", FieldWorkStatus.InProgress, rowVersion: 9));

        await _gateway.SyncAsync();

        (await _orders.GetAsync("fw-1"))!.Attributes.Should().Contain("photoEvidenceStages", "[local]");
        (await _orders.GetBaseSnapshotAsync("fw-1"))!.RowVersion.Should().Equal([9]);
    }

    [Fact]
    public async Task OpenFieldWorkOrders_GetTheirEvidenceKeys_ClosedOnesAndThoseHeldDoNot()
    {
        await PulledAsync(Order("fw-open", FieldWorkStatus.Dispatched, 1));
        await PulledAsync(Order("fw-held", FieldWorkStatus.Dispatched, 1));
        await PulledAsync(Order("fw-done", FieldWorkStatus.Completed, 1));
        await PulledAsync(new ServiceOrder { Id = "other", Title = "other", OrderTypeId = "pole-census", Status = "Open", RowVersion = [1] });
        await _keys.SaveAsync("fw-held", "held-key");
        _photos.Keys["fw-open"] = "open-key";

        await _gateway.SyncAsync();

        _photos.KeyRequests.Should().Equal("fw-open");
        _keys.Keys.Should().Contain("fw-open", "open-key").And.Contain("fw-held", "held-key").And.HaveCount(2);
    }

    [Fact]
    public async Task AnUpstreamCtoRepairOrder_IsFieldWork_AndGetsItsEvidenceKey()
    {
        await PulledAsync(new ServiceOrder
        {
            Id = "repair-1", Title = "repair-1", OrderTypeId = CtoRepairOrderTypes.CtoRepairId, Status = FieldWorkStatus.Dispatched, RowVersion = [1],
        });
        _photos.Keys["repair-1"] = "repair-key";

        await _gateway.SyncAsync();

        _photos.KeyRequests.Should().Equal("repair-1");
        _keys.Keys.Should().Contain("repair-1", "repair-key");
    }
}
