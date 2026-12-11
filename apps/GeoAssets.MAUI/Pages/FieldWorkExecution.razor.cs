using GeoAssets.FieldService.FieldWork;
using GeoAssets.Identity.Authentication;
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


    [CascadingParameter] private Task<AuthenticationState>? AuthStateTask { get; set; }

    /// <summary>The order to work (XD01-642: opened from the Field work list); none = the first one still to be worked.</summary>
    [Parameter] public string? OrderId { get; set; }

    private ServiceOrder? _order;
    private Guid? _otherOwner;
    private string? _lastExplanation;
    private string? _syncNote;
    private bool _busy;

    // XD01-651: a measurement recorded on the order (FieldWorkMeasurements), without moving it.
    private string _measurementKey = string.Empty;
    private double _measurementValue;
    private string _measurementUnit = string.Empty;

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
        }
    }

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
            var queued = (await Actions.GetPendingInOrderAsync()).FirstOrDefault(a => a.Id == recording.ActionId);
            (_syncNote, _lastExplanation) = queued switch
            {
                null => ("Sent to the server.", null),
                { LastError: { } error } => ("Not sent: the server refused it.", error),
                _ => ("Saved on this device; it will be sent when you are back online.", null),
            };
            _order = await LocalServiceOrderStore.GetAsync(_order!.Id) ?? _order;
        }
        finally
        {
            _busy = false;
        }
    }
}
