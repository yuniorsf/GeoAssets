using FluentAssertions;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.NeutralOperator.UI.Services.FieldWork;
using GeoAssets.Shared.Services.Evidence;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Shared.Tests.Services.Offline;
using GeoAssets.Workflow.Orders;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.FieldWork;

/// <summary>
/// XD01-653's acceptance on the device side: a FTTH checklist worked offline on a real order syncs its answers, its photos
/// and its transitions once — the photos first, every action through the FTTH route (never the field-work one), and a
/// second sync sends nothing again.
/// </summary>
public sealed class FtthChecklistOfflineSyncTests
{
    private static readonly FtthDropInstallChecklistService Checklist = new(
        FtthDropInstallOrderTypes.Create(), new OrderType { Id = "cto-repair", DisplayName = "CTO Repair", InitialStateKey = "Open" });

    private readonly List<string> _log = [];
    private readonly InMemoryServiceOrderStore _orders = new();
    private readonly InMemoryFieldWorkActionQueue _actions = new();
    private readonly InMemoryMediaStagingStore _staging = new();
    private readonly InMemoryPhotoFiles _files = new();
    private readonly ScriptedTransitionClient _fieldWorkRoute = new();
    private readonly LoggingFtthRoute _ftthRoute;
    private readonly ScriptedPhotoClient _photos;
    private readonly FtthChecklistRecorder _steps;
    private readonly FieldWorkPhotoStager _stager;
    private readonly MauiSyncGateway _gateway;

    public FtthChecklistOfflineSyncTests()
    {
        _photos = new ScriptedPhotoClient(_log);
        _ftthRoute = new LoggingFtthRoute(_log);
        _steps = new FtthChecklistRecorder(_orders, new FieldWorkActionRecorder(_orders, _actions, new OrderTypeRegistry(), TimeProvider.System));
        _stager = new FieldWorkPhotoStager(_orders, _staging, _files, TimeProvider.System);
        var sync = new NoChangesSyncClient();
        _gateway = new MauiSyncGateway(
            _orders, new InMemoryActionOutbox(), new InMemorySyncCursorStore(), sync, TimeProvider.System,
            new FieldWorkActionReplayer(_actions, _fieldWorkRoute, _orders, sync, _ftthRoute),
            new FieldWorkPhotoUploader(_staging, _files, _photos));
    }

    private sealed class LoggingFtthRoute(List<string> log) : IFtthDropInstallTransitionClient
    {
        private byte _rowVersion;

        public List<(string Status, IReadOnlyDictionary<string, string>? Attributes, string? Key)> Calls { get; } = [];

        public Task<FieldWorkTransitionOutcome> AttemptTransitionAsync(
            string serviceOrderId, string newStatus, byte[] rowVersion, IReadOnlyDictionary<string, string>? attributes = null,
            double? deviceLongitude = null, double? deviceLatitude = null, string? idempotencyKey = null, CancellationToken ct = default)
        {
            log.Add($"ftth {serviceOrderId} {newStatus}");
            Calls.Add((newStatus, attributes, idempotencyKey));
            return Task.FromResult(FieldWorkTransitionOutcome.Success(newStatus, [++_rowVersion]));
        }
    }

    private sealed class NoChangesSyncClient : IFieldServiceSyncClient
    {
        public Task<IReadOnlyList<ServiceOrder>> PullSinceAsync(DateTime sinceUtc, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ServiceOrder>>([]);

        public Task<IReadOnlyList<RemoteSyncPushResult>> PushAsync(IReadOnlyList<PushServiceOrderItem> items, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RemoteSyncPushResult>>([]);
    }

    private async Task StepAsync(Func<ServiceOrder, FtthChecklistStepResult> step) =>
        (await _steps.RecordStepAsync("ftth-1", step)).Advanced.Should().BeTrue();

    [Fact]
    public async Task AChecklistWorkedOffline_SyncsItsPhotosFirst_ThenEveryStepThroughTheFtthRoute_Once()
    {
        var pulled = new ServiceOrder
        {
            Id = "ftth-1", Title = "Drop for cli-1", OrderTypeId = FtthDropInstallOrderTypes.FtthDropInstallId,
            Status = FtthDropInstallStatus.CrmSale, RowVersion = [9],
        };
        await _orders.UpsertAsync(pulled);
        await _orders.SaveBaseSnapshotAsync(pulled);

        // Offline: every step, and the four photos.
        await StepAsync(o => Checklist.RecordCtoArrival(o, TimeProvider.System));
        await StepAsync(o => Checklist.RecordCtoReading(o, -18.0, TimeProvider.System));
        await StepAsync(o => Checklist.RecordTagScan(o, "TAG-0001", TimeProvider.System));
        await StepAsync(o => Checklist.RecordPtoReadingAndVerifyBudget(o, -18.3, TimeProvider.System));
        await StepAsync(o => Checklist.RecordOntScan(o, "HWTC12345678", "AA:BB:CC:DD:EE:FF", TimeProvider.System));
        byte marker = 1;
        foreach (var slot in Enum.GetValues<FtthEvidenceSlot>())
            await _stager.StageFtthAsync("ftth-1", new EvidenceCaptureResult([0xFF, 0xD8, 0xFF, marker++], $"sig-{slot}"), slot);
        await StepAsync(o => Checklist.TryComplete(o, TimeProvider.System));
        (await _orders.GetAsync("ftth-1"))!.Status.Should().Be(FtthDropInstallStatus.Activated);

        var first = await _gateway.SyncAsync();
        var again = await _gateway.SyncAsync();

        _log.Should().Equal(
            "photo ftth-1 CtoConnection", "photo ftth-1 DropAnchorTag", "photo ftth-1 PtoAndOnt", "photo ftth-1 CustomerSignOnGlass",
            $"ftth ftth-1 {FtthDropInstallStatus.CtoPortTest}", $"ftth ftth-1 {FtthDropInstallStatus.DropLaunch}",
            $"ftth ftth-1 {FtthDropInstallStatus.TagAffixed}", $"ftth ftth-1 {FtthDropInstallStatus.PtoPower}",
            $"ftth ftth-1 {FtthDropInstallStatus.OntProvisioned}", $"ftth ftth-1 {FtthDropInstallStatus.Activated}");
        _fieldWorkRoute.Calls.Should().BeEmpty("a FTTH order never goes through the field-work route");
        _photos.Uploads.Should().OnlyContain(u => u.Slot != null && u.Stage == null);
        _ftthRoute.Calls.Select(c => c.Key).Should().OnlyHaveUniqueItems().And.NotContainNulls();
        _ftthRoute.Calls[3].Attributes.Should().Contain(FtthDropInstallTransitioner.OpmReadingPassedAttributeKey, "true");
        _ftthRoute.Calls.Should().OnlyContain(c => c.Attributes == null || !c.Attributes.ContainsKey(ServiceOrderFtthEvidenceAttributes.CapturedSlotsKey),
            "the slots go to the server with the photos, never as an action's answer");
        first.PhotosUploaded.Should().Be(4);
        first.ActionsApplied.Should().Be(6);
        again.PhotosUploaded.Should().Be(0);
        again.ActionsApplied.Should().Be(0);
        _staging.All.Should().BeEmpty("the order's actions all went through, so its photos leave the device");
    }

    [Fact]
    public async Task OnAHostWithoutTheFtthRoute_AFtthOrdersActionsWaitInTheQueue()
    {
        var replayer = new FieldWorkActionReplayer(_actions, _fieldWorkRoute, _orders, new NoChangesSyncClient());
        await _orders.UpsertAsync(new ServiceOrder
        {
            Id = "ftth-1", Title = "Drop", OrderTypeId = FtthDropInstallOrderTypes.FtthDropInstallId, Status = FtthDropInstallStatus.CrmSale,
        });
        await StepAsync(o => Checklist.RecordCtoArrival(o, TimeProvider.System));

        var replay = await replayer.ReplayAsync();

        replay.Applied.Should().Be(0);
        _fieldWorkRoute.Calls.Should().BeEmpty();
        (await _actions.GetPendingInOrderAsync()).Should().ContainSingle();
    }
}
