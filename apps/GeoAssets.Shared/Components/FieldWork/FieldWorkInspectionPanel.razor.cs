using GeoAssets.FieldService.FieldWork;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Services.FieldWork;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Shared.Components.FieldWork;

/// <summary>
/// XD01-645: a completed field-work order's Bill-of-Quantities lines and its <em>Inspect</em> action — the supervisor's
/// sign-off (<see cref="IFieldWorkInspectionClient"/>), offered to a caller holding <see cref="InspectPermission"/>. Inspected,
/// the host gets the outcome (the posted US, amount and posting count); a changed order or a refusal (already inspected,
/// XD01-625, or a BoQ item the catalog doesn't hold) stays here as a notice.
/// </summary>
public sealed partial class FieldWorkInspectionPanel
{
    public const string InspectPermission = "serviceorders:approve";

    [Inject] private IServiceProvider ServiceProvider { get; set; } = null!;
    [Inject] private ILogger<FieldWorkInspectionPanel> Logger { get; set; } = null!;

    [Parameter, EditorRequired] public FieldWorkOrderSummary Order { get; set; } = null!;
    [Parameter] public EventCallback<FieldWorkInspectionOutcome> OnInspected { get; set; }

    private bool _mayInspect;
    private bool _inspecting;
    private FieldWorkInspectionResult? _refusal;
    private string? _refusalMessage;
    private string? _error;
    private string? _shownOrderId;

    private string RefusalText => _refusal switch
    {
        FieldWorkInspectionResult.Stale => L["fieldWorkInspection.stale"],
        FieldWorkInspectionResult.NotFound => L["fieldWorkInspection.notFound"],
        _ => _refusalMessage ?? L["fieldWorkInspection.refused"],
    };

    protected override async Task OnInitializedAsync()
    {
        var authorization = ServiceProvider.GetService<IGeoAuthorizationService>();
        _mayInspect = ServiceProvider.GetService<IFieldWorkInspectionClient>() is not null
            && authorization is not null
            && await authorization.HasPermissionAsync(InspectPermission);
    }

    protected override void OnParametersSet()
    {
        if (string.Equals(_shownOrderId, Order.Id, StringComparison.Ordinal)) return;
        _shownOrderId = Order.Id;
        _refusal = null;
        _refusalMessage = null;
        _error = null;
    }

    private async Task InspectAsync()
    {
        var client = ServiceProvider.GetService<IFieldWorkInspectionClient>();
        if (client is null) return;

        _inspecting = true;
        _refusal = null;
        _error = null;
        try
        {
            var outcome = await client.InspectAsync(Order.Id, Order.RowVersion);
            if (outcome.Result == FieldWorkInspectionResult.Inspected)
            {
                await OnInspected.InvokeAsync(outcome);
                return;
            }

            _refusal = outcome.Result;
            _refusalMessage = outcome.Message;
        }
        catch (HttpRequestException ex)
        {
            Logger.LogWarning(ex, "The inspection failed");
            _error = L["fieldWorkInspection.failed"];
        }
        finally
        {
            _inspecting = false;
        }
    }
}
