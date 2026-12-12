using System.Net;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Services.FieldWork;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Shared.Components.FieldWork;

/// <summary>
/// XD01-650: dispatches one Scheduled (or, to re-dispatch, Dispatched) field-work order to a contractor's technician. The
/// contractors are those holding this organization's grant for the order's type and the technicians their signed-in users
/// (<see cref="ContractorDispatchOptions"/>, from Contractor access' reads of <see cref="IScopedRoleAdministrationClient"/>);
/// the dispatch goes through <see cref="IFieldWorkDispatchClient"/>. Its refusals stay in the dialog: no grant or grants of
/// different scopes point to Contractor access, a changed order asks for a reload.
/// </summary>
public sealed partial class FieldWorkDispatchDialog
{
    /// <summary>The organization admin page holding Contractor access.</summary>
    public const string ContractorAccessHref = "admin/organizations";

    [Inject] private IServiceProvider ServiceProvider { get; set; } = null!;
    [Inject] private ILogger<FieldWorkDispatchDialog> Logger { get; set; } = null!;

    [Parameter] public bool Visible { get; set; }
    [Parameter] public Guid OrganizationId { get; set; }
    [Parameter] public FieldWorkOrderSummary? Order { get; set; }
    [Parameter] public EventCallback OnDispatched { get; set; }
    [Parameter] public EventCallback OnCancel { get; set; }

    private bool _wasVisible;
    private bool _loading;
    private bool _forbidden;
    private bool _dispatching;
    private IReadOnlyList<ContractorDispatchOption> _contractors = [];
    private Guid? _contractorId;
    private string? _technicianId;
    private FieldWorkDispatchResult? _refusal;
    private string? _refusalMessage;
    private string? _error;

    private ContractorDispatchOption? SelectedContractor =>
        _contractorId is { } id ? _contractors.FirstOrDefault(c => c.OrganizationId == id) : null;

    private string RefusalText => _refusal switch
    {
        FieldWorkDispatchResult.ContractorNotGranted => L["fieldWorkDispatch.notGranted"],
        FieldWorkDispatchResult.ContractorGrantAmbiguous => L["fieldWorkDispatch.ambiguous"],
        FieldWorkDispatchResult.Stale => L["fieldWorkDispatch.stale"],
        FieldWorkDispatchResult.NotFound => L["fieldWorkDispatch.notFound"],
        _ => _refusalMessage ?? L["fieldWorkDispatch.refused"],
    };

    protected override async Task OnParametersSetAsync()
    {
        var opening = Visible && !_wasVisible;
        _wasVisible = Visible;
        if (!opening || Order is null) return;

        _contractorId = null;
        _technicianId = null;
        _refusal = null;
        _refusalMessage = null;
        _error = null;
        _forbidden = false;
        await LoadAsync(Order);
    }

    private async Task LoadAsync(FieldWorkOrderSummary order)
    {
        var client = ServiceProvider.GetService<IScopedRoleAdministrationClient>();
        if (client is null) return;

        _loading = true;
        try
        {
            var grants = await client.GetIssuedGrantsAsync(OrganizationId);
            var users = await client.GetContractedUsersAsync(OrganizationId);
            _contractors = ContractorDispatchOptions.Build(OrganizationId, order.OrderTypeId, grants, users);
        }
        catch (ScopedRoleAdministrationException ex) when (ex.StatusCode == (int)HttpStatusCode.Forbidden)
        {
            _forbidden = true;
            _contractors = [];
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to load the contractors for a field-work dispatch");
            _error = L["fieldWorkDispatch.loadFailed"];
            _contractors = [];
        }
        finally
        {
            _loading = false;
        }
    }

    private void OnContractorChanged(ChangeEventArgs e)
    {
        _contractorId = Guid.TryParse(e.Value?.ToString(), out var id) ? id : null;
        _technicianId = null;
        _refusal = null;
    }

    private void OnTechnicianChanged(ChangeEventArgs e)
    {
        var value = e.Value?.ToString();
        _technicianId = string.IsNullOrEmpty(value) ? null : value;
        _refusal = null;
    }

    private async Task DispatchAsync()
    {
        var client = ServiceProvider.GetService<IFieldWorkDispatchClient>();
        if (client is null || Order is null || _contractorId is not { } contractor || _technicianId is null) return;

        _dispatching = true;
        _refusal = null;
        _error = null;
        try
        {
            var outcome = await client.DispatchAsync(Order.Id, contractor, _technicianId, Order.RowVersion);
            if (outcome.Result == FieldWorkDispatchResult.Dispatched)
            {
                await OnDispatched.InvokeAsync();
                return;
            }

            _refusal = outcome.Result;
            _refusalMessage = outcome.Message;
        }
        catch (HttpRequestException ex)
        {
            Logger.LogWarning(ex, "The field-work dispatch failed");
            _error = L["fieldWorkDispatch.failed"];
        }
        finally
        {
            _dispatching = false;
        }
    }

    private Task CancelAsync() => _dispatching ? Task.CompletedTask : OnCancel.InvokeAsync();
}
