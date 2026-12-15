using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Identity.Authentication;
using GeoAssets.MAUI.Services.FieldWork;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Maui.Devices.Sensors;

namespace GeoAssets.MAUI.Pages;

public sealed partial class FieldWorkExecution
{
    [Inject] private ILocalServiceOrderStore LocalServiceOrderStore { get; set; } = default!;
    [Inject] private FieldWorkActionRecorder Recorder { get; set; } = default!;
    [Inject] private ILocalFieldWorkActionQueue Actions { get; set; } = default!;
    [Inject] private OfflineSyncCoordinator Sync { get; set; } = default!;
    [Inject] private TimeProvider TimeProvider { get; set; } = default!;
    [Inject] private ICurrentUserAccessor CurrentUserAccessor { get; set; } = default!;
    [Inject] private FieldWorkItemCodeCache ItemCodes { get; set; } = default!;


    [CascadingParameter] private Task<AuthenticationState>? AuthStateTask { get; set; }

    /// <summary>The order to work (XD01-642: opened from the Field work list); none = the first one still to be worked.</summary>
    [Parameter] public string? OrderId { get; set; }

    private ServiceOrder? _order;
    private Guid? _otherOwner;
    private string? _lastExplanation;
    private string? _syncNote;
    private bool _busy;

    // XD01-671: the last action while it waits for the network, so a later (background) sync can settle its note.
    private Guid? _waitingActionId;

    // XD01-651: a measurement recorded on the order (FieldWorkMeasurements), without moving it.
    private string _measurementKey = string.Empty;
    private double _measurementValue;
    private string _measurementUnit = string.Empty;

    // XD01-673: a BoQ line being added (an item code already on the order replaces its quantity).
    private string _boqItemCode = string.Empty;
    private decimal _boqQuantity;

    // XD01-674: the order's US catalog codes the picker offers (as the device last fetched them; the server checks each).
    private IReadOnlyList<UsCatalogItemCode> _itemCodes = [];

    // Electrical APR checklist fields — SafetyChecklistSchemas.ElectricalAprSchema's required booleans.
    private bool _circuitDeenergized;
    private bool _lockoutTagoutApplied;
    private bool _voltageAbsenceVerified;
    private bool _groundingApplied;
    private bool _ppeInspected;
    private bool _workAreaIsolated;
    private bool _fallProtectionAnchored;
    private bool _riskAnalysisSignedByCrew;
    private bool _nr35PoleStructuralIntegrity;
    private bool _nr35WeatherConditionsAcceptable;

    protected override async Task OnInitializedAsync()
    {
        if (AuthStateTask is not null) await AuthStateTask;
        Sync.Changed += OnSyncChanged;

        var orders = await LocalServiceOrderStore.GetAllAsync();
        _order = string.IsNullOrEmpty(OrderId)
            ? orders.FirstOrDefault(o =>
                FieldWorkRoutes.IsFieldWorkOrderType(o.OrderTypeId)
                && o.Status is not (FieldWorkStatus.Inspected or FieldWorkStatus.ConflictReview or FieldWorkStatus.Cancelled))
            : orders.FirstOrDefault(o => string.Equals(o.Id, OrderId, StringComparison.Ordinal) && FieldWorkRoutes.IsFieldWorkOrderType(o.OrderTypeId));

        if (_order is not null)
        {
            var user = await CurrentUserAccessor.GetCurrentUserAsync();
            _otherOwner = ServiceOrderOwnership.OtherOwnerOf(_order, user?.OrganizationId ?? Guid.Empty);
            _itemCodes = await ItemCodes.GetAsync(_order.Id);
        }
    }

    private string? DescriptionOf(string itemCode) =>
        _itemCodes.FirstOrDefault(c => string.Equals(c.ItemCode, itemCode, StringComparison.Ordinal))?.Description;

    private bool IsElectricalChecklistComplete() =>
        _circuitDeenergized && _lockoutTagoutApplied && _voltageAbsenceVerified && _groundingApplied
        && _ppeInspected && _workAreaIsolated && _fallProtectionAnchored && _riskAnalysisSignedByCrew
        && _nr35PoleStructuralIntegrity && _nr35WeatherConditionsAcceptable;

    private Task AcceptAndDepartAsync() => AttemptAsync(FieldWorkStatus.EnRoute);

    private async Task ConfirmArrivalAsync()
    {
        var status = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
        if (status != PermissionStatus.Granted)
        {
            _lastExplanation = "Location permission was not granted.";
            return;
        }

        var request = new GeolocationRequest(GeolocationAccuracy.Best, TimeSpan.FromSeconds(10));
        var location = await Geolocation.Default.GetLocationAsync(request);
        if (location is null)
        {
            _lastExplanation = "Unable to determine device location.";
            return;
        }

        await AttemptAsync(FieldWorkStatus.OnSite, deviceLongitude: location.Longitude, deviceLatitude: location.Latitude);
    }

    private Task StartWorkAsync() => AttemptAsync(FieldWorkStatus.InProgress);

    private Task SubmitChecklistAndStartWorkAsync()
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["circuitDeenergized"] = "true",
            ["lockoutTagoutApplied"] = "true",
            ["voltageAbsenceVerified"] = "true",
            ["groundingApplied"] = "true",
            ["ppeInspected"] = "true",
            ["workAreaIsolated"] = "true",
            ["fallProtectionAnchored"] = "true",
            ["riskAnalysisSignedByCrew"] = "true",
            ["nr35_pole_structural_integrity"] = "true",
            ["nr35_weatherConditionsAcceptable"] = "true",
            ["aprSignedAtUtc"] = TimeProvider.GetUtcNow().UtcDateTime.ToString("O"),
        };

        return AttemptAsync(FieldWorkStatus.InProgress, attributes: attributes);
    }

    private Task SuspendAsync() => AttemptAsync(FieldWorkStatus.Suspended);

    private Task ResumeAsync() => AttemptAsync(FieldWorkStatus.InProgress);

    private Task CompleteAsync() => AttemptAsync(FieldWorkStatus.Completed);

    private Task RecordMeasurementAsync()
    {
        if (_order is null || string.IsNullOrWhiteSpace(_measurementKey) || string.IsNullOrWhiteSpace(_measurementUnit)) return Task.CompletedTask;

        var measurement = new FieldWorkMeasurement(_measurementKey.Trim(), _measurementValue, _measurementUnit.Trim(), TimeProvider.GetUtcNow().UtcDateTime);
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [FieldWorkMeasurements.AttributeKey] = FieldWorkMeasurements.Append(_order.Attributes, measurement),
        };
        return AttemptAsync(_order.Status, attributes);
    }

    /// <summary>XD01-673: records the line on the order without moving it — offline-first, like a measurement.</summary>
    private Task SetBoqLineAsync()
    {
        if (_order is null) return Task.CompletedTask;
        if (string.IsNullOrWhiteSpace(_boqItemCode) || _boqQuantity <= 0)
        {
            _lastExplanation = "Enter an item code and a quantity greater than zero.";
            return Task.CompletedTask;
        }

        var lines = FieldWorkBoqLines.Set(_order.Attributes, _boqItemCode, _boqQuantity);
        if (FieldWorkBoqLines.Validate(lines) is { } refusal)
        {
            _lastExplanation = refusal;
            return Task.CompletedTask;
        }

        _boqItemCode = string.Empty;
        _boqQuantity = 0;
        return AttemptAsync(_order.Status, new Dictionary<string, string>(StringComparer.Ordinal) { [ServiceOrderBoqAttributes.BoqLinesKey] = lines });
    }

    private Task RemoveBoqLineAsync(string itemCode) =>
        _order is null
            ? Task.CompletedTask
            : AttemptAsync(_order.Status, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ServiceOrderBoqAttributes.BoqLinesKey] = FieldWorkBoqLines.Remove(_order.Attributes, itemCode),
            });

    /// <summary>
    /// XD01-651: records the transition on the device (<see cref="FieldWorkActionRecorder"/>) — refused here only for an
    /// edge the field-work graph doesn't have — then asks for a sync, which replays it through the guarded route. Online,
    /// the answer is known when the sync ends (sent, or refused with the server's reason); offline, it stays queued.
    /// </summary>
    private async Task AttemptAsync(
        string newStatus,
        IReadOnlyDictionary<string, string>? attributes = null,
        double? deviceLongitude = null,
        double? deviceLatitude = null)
    {
        if (_order is null || _busy) return;

        _busy = true;
        _lastExplanation = null;
        _syncNote = null;
        StateHasChanged();

        try
        {
            var recording = await Recorder.RecordAsync(_order.Id, newStatus, attributes, deviceLongitude, deviceLatitude);
            if (!recording.Recorded)
            {
                _lastExplanation = recording.RefusalReason;
                return;
            }

            _order = recording.Order;
            _syncNote = "Saved on this device.";
            StateHasChanged();

            await Sync.SyncAsync(OfflineSyncReason.OnDemand);
            await SettleAsync(recording.ActionId);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Reads the action's state after a sync into the note, and the order as the device now holds it.</summary>
    private async Task SettleAsync(Guid? actionId)
    {
        var queued = (await Actions.GetPendingInOrderAsync()).FirstOrDefault(a => a.Id == actionId);
        (_syncNote, _lastExplanation) = FieldWorkSyncNote.Of(queued);
        _waitingActionId = FieldWorkSyncNote.IsWaiting(queued) ? actionId : null;
        if (_order is not null) _order = await LocalServiceOrderStore.GetAsync(_order.Id) ?? _order;
    }

    /// <summary>
    /// XD01-671: a sync the page didn't ask for (reconnection, the periodic one) settles the waiting action's note —
    /// "Sent to the server." once it went out — instead of leaving "it will be sent" on screen. Re-read on every change
    /// (a cheap local read): the run's end is raised before its task completes, so <c>IsRunning</c> can't tell it apart.
    /// </summary>
    private void OnSyncChanged(object? sender, EventArgs e)
    {
        if (_waitingActionId is null || _busy) return;
        _ = InvokeAsync(SettleWaitingActionAsync);
    }

    private async Task SettleWaitingActionAsync()
    {
        if (_waitingActionId is not { } actionId || _busy) return;
        try
        {
            await SettleAsync(actionId);
        }
        catch (Exception ex)
        {
            // An event-driven refresh has no caller to throw to: the page shows what went wrong instead.
            _lastExplanation = ex.Message;
        }

        StateHasChanged();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Sync.Changed -= OnSyncChanged;
        base.Dispose(disposing);
    }
}
