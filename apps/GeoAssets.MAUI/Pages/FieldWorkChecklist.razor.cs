using GeoAssets.FieldService.FieldWork;
using GeoAssets.MAUI.Services.Evidence;
using GeoAssets.MAUI.Services.Scanning;
using GeoAssets.NeutralOperator.UI.Services.FieldWork;
using GeoAssets.NeutralOperator.UI.Services.Scanning;
using GeoAssets.Shared.Services.Evidence;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace GeoAssets.MAUI.Pages;

/// <summary>
/// XD01-653: the FTTH drop-install checklist on a real FTTH order synced to the device (<see cref="OrderId"/>), offline or
/// not. Each step is recorded on the device and queued (<see cref="FtthChecklistRecorder"/>), each evidence photo is signed
/// with the order's evidence key and kept for upload (<see cref="FieldWorkPhotoStager"/>), and a sync is started after each
/// so it goes out at once when the device is online. A failed optical budget that needs an upstream CTO repair is recorded
/// on the order for dispatch — no repair order is created on the device.
/// </summary>
public sealed partial class FieldWorkChecklist
{
    private static readonly OrderType FtthOrderType = FtthDropInstallOrderTypes.Create();
    private static readonly OrderType CtoRepairOrderType = new() { Id = "cto-repair", DisplayName = "CTO Repair", InitialStateKey = "Open" };
    private static readonly FtthDropInstallChecklistService Checklist = new(FtthOrderType, CtoRepairOrderType);

    [Inject] private ILocalServiceOrderStore LocalServiceOrderStore { get; set; } = default!;
    [Inject] private FtthChecklistRecorder StepRecorder { get; set; } = default!;
    [Inject] private FieldWorkPhotoStager PhotoStager { get; set; } = default!;
    [Inject] private FieldWorkEvidenceKeyCache EvidenceKeys { get; set; } = default!;
    [Inject] private ILocalFieldWorkActionQueue Actions { get; set; } = default!;
    [Inject] private OfflineSyncCoordinator Sync { get; set; } = default!;
    [Inject] private MauiEvidenceCaptureGateway EvidenceGateway { get; set; } = default!;
    [Inject] private TimeProvider TimeProvider { get; set; } = default!;

    [CascadingParameter] private Task<AuthenticationState>? AuthStateTask { get; set; }

    [Parameter] public string? OrderId { get; set; }

    private bool _loaded;
    private ServiceOrder? _order;
    private string? _technicianId;
    private double _ctoReadingDbm;
    private double _ptoReadingDbm;
    private string? _scannedFsan;
    private string? _scannedMac;
    private string? _lastExplanation;
    private string? _syncNote;
    private bool _repairRequested;
    private bool _busy;
    private IReadOnlySet<FtthEvidenceSlot> _capturedSlots = new HashSet<FtthEvidenceSlot>();

    protected override async Task OnParametersSetAsync()
    {
        var authState = AuthStateTask is null ? null : await AuthStateTask;
        _technicianId = authState?.User.Identity?.Name ?? "unknown-technician";
        await ReloadAsync();
        _loaded = true;
    }

    private Task RecordCtoArrivalAsync() => StepAsync(o => Checklist.RecordCtoArrival(o, TimeProvider));

    private Task RecordCtoReadingAsync() => StepAsync(o => Checklist.RecordCtoReading(o, _ctoReadingDbm, TimeProvider));

    private async Task ScanYellowTagAsync()
    {
        var scanned = await MauiBarcodeScanGateway.ScanAsync(ExpectedScanField.YellowTagId);
        if (!scanned.IsValid)
        {
            _lastExplanation = scanned.RejectionReason;
            return;
        }

        await StepAsync(o => Checklist.RecordTagScan(o, scanned.NormalizedValue!, TimeProvider));
    }

    private Task RecordPtoReadingAsync() => StepAsync(o => Checklist.RecordPtoReadingAndVerifyBudget(o, _ptoReadingDbm, TimeProvider));

    private async Task ScanOntFsanAsync()
    {
        var scanned = await MauiBarcodeScanGateway.ScanAsync(ExpectedScanField.OntFsan);
        _lastExplanation = scanned.IsValid ? null : scanned.RejectionReason;
        if (scanned.IsValid) _scannedFsan = scanned.NormalizedValue;
        StateHasChanged();
    }

    private async Task ScanOntMacAsync()
    {
        var scanned = await MauiBarcodeScanGateway.ScanAsync(ExpectedScanField.OntMacAddress);
        _lastExplanation = scanned.IsValid ? null : scanned.RejectionReason;
        if (scanned.IsValid) _scannedMac = scanned.NormalizedValue;
        StateHasChanged();
    }

    private Task RecordOntScanAsync() => StepAsync(o => Checklist.RecordOntScan(o, _scannedFsan!, _scannedMac!, TimeProvider));

    private async Task CaptureEvidenceAsync(FtthEvidenceSlot slot)
    {
        if (_order is null || _busy) return;

        var key = await EvidenceKeys.GetAsync(_order.Id);
        if (key is null)
        {
            _lastExplanation = "This order has no evidence key on the device yet: sync once while online, then take the photo.";
            return;
        }

        _busy = true;
        try
        {
            var context = new EvidenceCaptureContext(_order.Id, _technicianId ?? "unknown-technician", slot.ToString(), TimeProvider.GetUtcNow(), CompassHeadingDegrees: null);
            EvidenceCaptureResult capture;
            try
            {
                capture = await EvidenceGateway.CaptureAsync(context, key);
            }
            catch (EvidenceCaptureRejectedException ex)
            {
                _lastExplanation = ex.Message;
                return;
            }

            await PhotoStager.StageFtthAsync(_order.Id, capture, slot);
            _lastExplanation = null;
            _syncNote = "Photo saved on this device; it is uploaded with the next sync.";
            await ReloadAsync();
            StateHasChanged();
            await Sync.SyncAsync(OfflineSyncReason.OnDemand);
            await ReloadAsync();
        }
        finally
        {
            _busy = false;
        }
    }

    private Task TryCompleteAsync() => StepAsync(o => Checklist.TryComplete(o, TimeProvider));

    private async Task StepAsync(Func<ServiceOrder, FtthChecklistStepResult> step)
    {
        if (_order is null || _busy) return;

        _busy = true;
        _syncNote = null;
        StateHasChanged();
        try
        {
            var outcome = await StepRecorder.RecordStepAsync(_order.Id, step);
            _order = outcome.Order ?? _order;
            _lastExplanation = outcome.Explanation;
            _repairRequested = outcome.UpstreamRepairRequested;
            if (outcome.ActionId is not { } actionId) return;

            _syncNote = "Saved on this device.";
            StateHasChanged();

            await Sync.SyncAsync(OfflineSyncReason.OnDemand);
            var queued = (await Actions.GetPendingInOrderAsync()).FirstOrDefault(a => a.Id == actionId);
            _syncNote = queued switch
            {
                null => "Sent to the server.",
                { LastError: not null } => "Not sent: the server refused it.",
                _ => "Saved on this device; it will be sent when you are back online.",
            };
            if (queued?.LastError is { } error)
                _lastExplanation = error;
            await ReloadAsync();
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ReloadAsync()
    {
        var order = string.IsNullOrEmpty(OrderId) ? null : await LocalServiceOrderStore.GetAsync(OrderId);
        _order = order is not null && FieldWorkRoutes.IsFtthDropInstallOrderType(order.OrderTypeId) ? order : null;
        _capturedSlots = _order is null ? new HashSet<FtthEvidenceSlot>() : ServiceOrderFtthEvidenceAttributes.ReadCapturedSlots(_order.Attributes);
    }
}
