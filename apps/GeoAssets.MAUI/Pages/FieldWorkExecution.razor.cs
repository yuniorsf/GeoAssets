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
    [Inject] private IFieldWorkTransitionClient TransitionClient { get; set; } = default!;
    [Inject] private TimeProvider TimeProvider { get; set; } = default!;
    [Inject] private ICurrentUserAccessor CurrentUserAccessor { get; set; } = default!;


    [CascadingParameter] private Task<AuthenticationState>? AuthStateTask { get; set; }

    /// <summary>The order to work (XD01-642: opened from the Field work list); none = the first one still to be worked.</summary>
    [Parameter] public string? OrderId { get; set; }

    private ServiceOrder? _order;
    private Guid? _otherOwner;
    private string? _lastExplanation;
    private bool _busy;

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

    private async Task AttemptAsync(
        string newStatus,
        IReadOnlyDictionary<string, string>? attributes = null,
        double? deviceLongitude = null,
        double? deviceLatitude = null)
    {
        if (_order is null || _busy) return;

        _busy = true;
        _lastExplanation = null;
        StateHasChanged();

        try
        {
            var outcome = await TransitionClient.AttemptTransitionAsync(
                _order.Id, newStatus, _order.RowVersion, attributes, deviceLongitude, deviceLatitude);

            if (!outcome.Succeeded)
            {
                _lastExplanation = outcome.RejectionReason;
                return;
            }

            if (attributes is not null)
            {
                foreach (var (key, value) in attributes)
                    _order.Attributes[key] = value;
            }

            _order.Status = outcome.NewStatus!;
            _order = WithRowVersion(_order, outcome.NewRowVersion!);

            await LocalServiceOrderStore.UpsertAsync(_order);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>
    /// <see cref="ServiceOrder.RowVersion"/> is <c>init</c>-only, so advancing it on an in-memory
    /// instance (the server already persisted the real row) needs a full copy — same field list
    /// as <c>InspectionCommitService.CopyWithRowVersion</c>'s own private helper.
    /// </summary>
    private static ServiceOrder WithRowVersion(ServiceOrder source, byte[] rowVersion) => new()
    {
        Id = source.Id,
        RowVersion = rowVersion,
        Title = source.Title,
        Description = source.Description,
        OrderTypeId = source.OrderTypeId,
        Status = source.Status,
        Priority = source.Priority,
        CreatedBy = source.CreatedBy,
        AssignedTo = source.AssignedTo,
        OrganizationId = source.OrganizationId,
        CreatedAt = source.CreatedAt,
        UpdatedAt = source.UpdatedAt,
        ScheduledAt = source.ScheduledAt,
        CompletedAt = source.CompletedAt,
        Attributes = source.Attributes,
        Features = source.Features,
        SelectionSpec = source.SelectionSpec,
        FeatureIds = source.FeatureIds,
        ParentOrderId = source.ParentOrderId,
    };
}
