using System.Globalization;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Recalculation;
using GeoAssets.IpBilling.Repositories;
using Microsoft.AspNetCore.Components;

namespace GeoAssets.IpBilling.UI.Components;

/// <summary>
/// A Distribuidora's lamp-detail requirement and the recalculation of its Fiscalização/Ofício
/// postings with its lamp chart (XD01-320): the "required from" competência (the page's own
/// <c>ip-billing:reference-manage</c> gate), then — with <see cref="LedgerPermission"/> — preview,
/// apply (only a preview without errors) and the correction history, newest first.
/// </summary>
public sealed partial class DistribuidoraInspectionRecalculationPanel
{
    public const string LedgerPermission = "ip-billing:ledger-manual";
    public const int HistoryPageSize = 25;

    [Inject] private IInspectionRecalculationRestClient Client { get; set; } = null!;
    [Inject] private IDistribuidoraRepository Distribuidoras { get; set; } = null!;
    [Inject] private IGeoAuthorizationService AuthService { get; set; } = null!;

    [Parameter, EditorRequired] public Guid DistribuidoraId { get; set; }

    private Guid? _loadedDistribuidoraId;
    private bool? _canRecalculate;
    private bool _busy;
    private string? _requiredFrom;
    private string? _requiredFromMessage;
    private InspectionRecalculationPreview? _preview;
    private string? _status;
    private string? _error;
    private IReadOnlyList<FaturamentoPostingCorrection> _history = [];
    private int _historyTotal;
    private int _historyPage = 1;

    /// <summary>Whether <paramref name="preview"/> can be applied: it has postings and no error.</summary>
    public static bool CanApply(InspectionRecalculationPreview? preview) =>
        preview is { HasErrors: false, Items.Count: > 0 };

    protected override async Task OnParametersSetAsync()
    {
        if (DistribuidoraId == _loadedDistribuidoraId) return;

        _loadedDistribuidoraId = DistribuidoraId;
        _preview = null;
        _status = null;
        _error = null;
        _requiredFromMessage = null;
        _historyPage = 1;

        try
        {
            var distribuidora = await Distribuidoras.GetByIdAsync(DistribuidoraId);
            _requiredFrom = distribuidora?.LampDetailRequiredFrom;
            _canRecalculate ??= await AuthService.HasPermissionAsync(LedgerPermission);
            if (_canRecalculate == true) await LoadHistoryAsync();
        }
        catch (Exception ex)
        {
            _error = L.GetString("admin.ipBilling.distribuidoras.loadError", IpBillingErrorText.ForException(ex, L));
        }
    }

    private Task SaveRequiredFromAsync() => SetRequiredFromAsync(_requiredFrom);

    private Task ClearRequiredFromAsync() => SetRequiredFromAsync(null);

    private async Task SetRequiredFromAsync(string? competencia)
    {
        var value = string.IsNullOrWhiteSpace(competencia) ? null : competencia.Trim();
        if (value is not null && !LampDetailRequirement.IsValidCompetencia(value))
        {
            _requiredFromMessage = L["admin.ipBilling.distribuidoras.recalc.lampDetailInvalid"];
            return;
        }

        _busy = true;
        try
        {
            await Client.SetLampDetailRequiredFromAsync(DistribuidoraId, value);
            _requiredFrom = value;
            _requiredFromMessage = L["admin.ipBilling.distribuidoras.recalc.lampDetailSaved"];
        }
        catch (Exception ex)
        {
            _requiredFromMessage = L.GetString("admin.ipBilling.distribuidoras.saveError", IpBillingErrorText.ForException(ex, L));
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task PreviewAsync()
    {
        _busy = true;
        _status = null;
        _error = null;
        try
        {
            _preview = await Client.PreviewAsync(DistribuidoraId);
        }
        catch (Exception ex)
        {
            _error = L.GetString("admin.ipBilling.distribuidoras.recalc.error", IpBillingErrorText.ForException(ex, L));
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ApplyAsync()
    {
        if (!CanApply(_preview)) return;

        _busy = true;
        _status = null;
        _error = null;
        try
        {
            var run = await Client.ApplyAsync(DistribuidoraId, _preview!.Token);
            _status = L.GetString(
                "admin.ipBilling.distribuidoras.recalc.applied",
                run.Items.Count(i => i.Outcome == InspectionRecalculationOutcome.Applied));
            _preview = null;
            _historyPage = 1;
            await LoadHistoryAsync();
        }
        catch (InspectionRecalculationStaleException ex)
        {
            _preview = ex.Current;
            _error = L["admin.ipBilling.distribuidoras.recalc.stale"];
        }
        catch (InspectionRecalculationBlockedException ex)
        {
            _preview = ex.Preview;
            _error = L["admin.ipBilling.distribuidoras.recalc.errorsBlock"];
        }
        catch (Exception ex)
        {
            _error = L.GetString("admin.ipBilling.distribuidoras.recalc.error", IpBillingErrorText.ForException(ex, L));
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task LoadHistoryAsync()
    {
        var result = await Client.GetCorrectionsPageAsync(DistribuidoraId, _historyPage, HistoryPageSize);
        _history = result.Items;
        _historyTotal = result.TotalCount;
    }

    private async Task GoToHistoryPageAsync(int page)
    {
        _historyPage = page;
        try
        {
            await LoadHistoryAsync();
        }
        catch (Exception ex)
        {
            _error = L.GetString("admin.ipBilling.distribuidoras.loadError", IpBillingErrorText.ForException(ex, L));
        }
    }

    private string Summary(InspectionRecalculationPreview preview) =>
        L.GetString(
            "admin.ipBilling.distribuidoras.recalc.summary",
            preview.Items.Count,
            preview.Items.Count(i => i.Outcome == InspectionRecalculationOutcome.Applied),
            preview.Items.Count(i => i.Outcome == InspectionRecalculationOutcome.Superseded),
            preview.Items.Count(i => i.Outcome == InspectionRecalculationOutcome.Unchanged),
            preview.Items.Count(i => i.ErrorCode is not null));

    private string DescribeOutcome(InspectionRecalculationItem item) =>
        item.Outcome is { } outcome
            ? L[$"admin.ipBilling.distribuidoras.recalc.outcome.{outcome}"]
            : L.GetString("admin.ipBilling.distribuidoras.recalc.itemError", IpBillingErrorText.Sanitize(item.ErrorMessage ?? item.ErrorCode));

    private static string FormatKwh(decimal kwh) => kwh.ToString("N4", CultureInfo.CurrentCulture);
}
