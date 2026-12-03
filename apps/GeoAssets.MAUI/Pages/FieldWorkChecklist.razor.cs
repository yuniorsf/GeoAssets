using System.Text.Json;
using GeoAssets.Core.Services;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.MAUI.Services.Evidence;
using GeoAssets.MAUI.Services.Scanning;
using GeoAssets.NeutralOperator.UI.Services.FieldWork;
using GeoAssets.NeutralOperator.UI.Services.Scanning;
using GeoAssets.Shared.Services.Evidence;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;

namespace GeoAssets.MAUI.Pages;

public sealed partial class FieldWorkChecklist
{
    private static readonly OrderType FtthOrderType = FtthDropInstallWorkflowGraph.BuildOrderType("ftth-drop-install", "FTTH Drop Install");
    private static readonly OrderType CtoRepairOrderType = new() { Id = "cto-repair", DisplayName = "CTO Repair", InitialStateKey = "Open" };
    private static readonly FtthDropInstallChecklistService Checklist = new(FtthOrderType, CtoRepairOrderType);

    [Inject] private ILocalServiceOrderStore LocalServiceOrderStore { get; set; } = default!;
    [Inject] private ILocalActionOutbox Outbox { get; set; } = default!;
    [Inject] private MauiEvidenceCaptureGateway EvidenceGateway { get; set; } = default!;
    [Inject] private IConfiguration Configuration { get; set; } = default!;
    [Inject] private TimeProvider TimeProvider { get; set; } = default!;

    [CascadingParameter] private Task<AuthenticationState>? AuthStateTask { get; set; }

    private ServiceOrder? _order;
    private string? _technicianId;
    private double _ctoReadingDbm;
    private double _ptoReadingDbm;
    private string? _scannedFsan;
    private string? _scannedMac;
    private string? _lastExplanation;
    private IReadOnlySet<FtthEvidenceSlot> _capturedSlots = new HashSet<FtthEvidenceSlot>();

    protected override async Task OnInitializedAsync()
    {
        var authState = AuthStateTask is null ? null : await AuthStateTask;
        _technicianId = authState?.User.Identity?.Name ?? "unknown-technician";

        _order = new ServiceOrder
        {
            Title = "FTTH drop install",
            Status = FtthDropInstallStatus.CrmSale,
            OrganizationId = Guid.NewGuid(),
            CreatedBy = _technicianId,
        };
    }

    private Task RecordCtoArrivalAsync() => ApplyStepAsync(() => Checklist.RecordCtoArrival(_order!, TimeProvider));

    private Task RecordCtoReadingAsync() => ApplyStepAsync(() => Checklist.RecordCtoReading(_order!, _ctoReadingDbm, TimeProvider));

    private async Task ScanYellowTagAsync()
    {
        var scanned = await MauiBarcodeScanGateway.ScanAsync(ExpectedScanField.YellowTagId);
        if (!scanned.IsValid)
        {
            _lastExplanation = scanned.RejectionReason;
            return;
        }

        await ApplyStepAsync(() => Checklist.RecordTagScan(_order!, scanned.NormalizedValue!, TimeProvider));
    }

    private Task RecordPtoReadingAsync() => ApplyStepAsync(() => Checklist.RecordPtoReadingAndVerifyBudget(_order!, _ptoReadingDbm, TimeProvider));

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

    private Task RecordOntScanAsync() => ApplyStepAsync(() => Checklist.RecordOntScan(_order!, _scannedFsan!, _scannedMac!, TimeProvider));

    private async Task CaptureEvidenceAsync(FtthEvidenceSlot slot)
    {
        var tenantSecret = Configuration["Evidence:TenantSecret"]
            ?? throw new InvalidOperationException("Evidence:TenantSecret is not configured — no real per-tenant secret-provisioning mechanism exists yet (XD01-244's own flagged gap).");

        var context = new EvidenceCaptureContext(_order!.Id, _technicianId ?? "unknown-technician", slot.ToString(), TimeProvider.GetUtcNow(), CompassHeadingDegrees: null);
        await EvidenceGateway.CaptureAsync(context, tenantSecret);

        FtthDropInstallChecklistService.RecordEvidencePhoto(_order, slot);
        _capturedSlots = ServiceOrderFtthEvidenceAttributes.ReadCapturedSlots(_order.Attributes);
        await PersistAsync();
    }

    private Task TryCompleteAsync() => ApplyStepAsync(() => Checklist.TryComplete(_order!, TimeProvider));

    private async Task ApplyStepAsync(Func<FtthChecklistStepResult> step)
    {
        var result = step();
        _lastExplanation = result.Succeeded ? null : result.Explanation;

        if (result.Succeeded)
            await PersistAsync();

        if (result.UpstreamRepairOrder is not null)
            await LocalServiceOrderStore.UpsertAsync(result.UpstreamRepairOrder);

        StateHasChanged();
    }

    private async Task PersistAsync()
    {
        await LocalServiceOrderStore.UpsertAsync(_order!);

        var sequenceNumber = await Outbox.NextSequenceNumberAsync();
        await Outbox.EnqueueAsync(new LocalOutboxEntry(
            Guid.NewGuid(), sequenceNumber, _order!.Id, JsonSerializer.Serialize(_order, GeoJsonSerializer.Options), TimeProvider.GetUtcNow().UtcDateTime, AttemptCount: 0, LastError: null));
    }
}
