using System.Text.Json;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Authentication;
using GeoAssets.MAUI.Services.FieldWork;
using GeoAssets.MAUI.Services.Navigation;
using GeoAssets.NeutralOperator.Application;
using GeoAssets.NeutralOperator.UI.Services.FieldWork;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Services.Offline;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;

namespace GeoAssets.MAUI.Pages;

public sealed partial class PoleCensusInspection
{
    /// <summary>XD01-646: holds while the census form is open and not queued, so the Back key asks before leaving it.</summary>
    [Inject] private UnsavedInputGuard UnsavedInput { get; set; } = default!;

    [Inject] private MauiPoleCensusGateway PoleCensusGateway { get; set; } = default!;
    [Inject] private ILocalServiceOrderStore LocalServiceOrderStore { get; set; } = default!;
    [Inject] private ILocalActionOutbox Outbox { get; set; } = default!;
    [Inject] private ICurrentUserAccessor CurrentUserAccessor { get; set; } = default!;
    [Inject] private TimeProvider TimeProvider { get; set; } = default!;

    [Parameter] public string PoleId { get; set; } = string.Empty;
    [CascadingParameter] private Task<AuthenticationState>? AuthStateTask { get; set; }

    private GeoFeature? _pole;
    private PoleCensusPoleLookupOutcome? _lookup;
    private bool _interlockPassed;
    private bool _queued;
    private string? _lastExplanation;
    private string? _technicianId;
    private Guid _organizationId;

    private string _structuralCondition = "Good";
    private bool _band500MmCompliant = true;
    private double _groundToLowestCableMeters;
    private double _powerToCommunicationBandMeters;
    private bool _unauthorizedCableDetected;
    private readonly string[] _occupantStatuses = new string[6];
    private readonly string?[] _occupantCnpjs = new string?[6];

    protected override async Task OnInitializedAsync()
    {
        var authState = AuthStateTask is null ? null : await AuthStateTask;
        _technicianId = authState?.User.Identity?.Name ?? "unknown-technician";

        var currentUser = await CurrentUserAccessor.GetCurrentUserAsync();
        _organizationId = currentUser?.OrganizationId ?? Guid.Empty;

        var lookup = await PoleCensusGateway.LookupPoleAsync(PoleId);
        _pole = lookup.Pole;
        _lookup = lookup.Outcome;
    }

    private string LookupError => _lookup switch
    {
        PoleCensusPoleLookupOutcome.Unavailable =>
            "This pole can't be loaded: you are offline and the map doesn't hold it. Open the census from the pole on the map, or go back online.",
        PoleCensusPoleLookupOutcome.Failed => "This pole couldn't be looked up. Try again.",
        _ => "This pole was not found.",
    };

    private async Task CheckInterlockAsync()
    {
        var fix = await MauiPoleCensusGateway.TryGetInterlockedFixAsync(_pole!);
        if (fix is null)
        {
            _lastExplanation = $"GPS accuracy or proximity (within {PoleCensusProximityGate.MaxProximityMeters:F0}m of the pole) failed the interlock; the census form will not open.";
            return;
        }

        _lastExplanation = null;
        _interlockPassed = true;
        UnsavedInput.Hold(this);
    }

    private async Task SubmitAsync()
    {
        var occupants = new List<PoleCensusOccupantSubmission>();
        for (var i = 0; i < 6; i++)
        {
            if (!string.IsNullOrEmpty(_occupantStatuses[i]))
                occupants.Add(new PoleCensusOccupantSubmission(i + 1, _occupantStatuses[i], _occupantCnpjs[i]));
        }

        var submission = new PoleCensusSubmission(
            _structuralCondition, _band500MmCompliant, _groundToLowestCableMeters, _powerToCommunicationBandMeters,
            occupants, _unauthorizedCableDetected);

        var order = PoleCensusInspectionService.CreateOrder(_pole!, _technicianId ?? "unknown-technician", _organizationId, TimeProvider);
        var result = PoleCensusInspectionService.RecordSubmission(order, submission, TimeProvider);

        _lastExplanation = result.Succeeded ? null : result.Explanation;
        if (!result.Succeeded)
        {
            StateHasChanged();
            return;
        }

        await LocalServiceOrderStore.UpsertAsync(order);

        var sequenceNumber = await Outbox.NextSequenceNumberAsync();
        await Outbox.EnqueueAsync(new LocalOutboxEntry(
            Guid.NewGuid(), sequenceNumber, order.Id, JsonSerializer.Serialize(order, GeoJsonSerializer.Options), TimeProvider.GetUtcNow().UtcDateTime, AttemptCount: 0, LastError: null));

        _queued = true;
        UnsavedInput.Release(this);
        StateHasChanged();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) UnsavedInput.Release(this);
        base.Dispose(disposing);
    }
}
