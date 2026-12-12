using System.Globalization;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Services.FieldWork;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Shared.Pages;

/// <summary>
/// XD01-650: the dispatcher's field-work orders, read from FieldService one page at a time (<see cref="IFieldWorkDispatchClient"/>,
/// <see cref="PageSize"/> per page), by state — Scheduled first, as those are the ones to dispatch — and the
/// <see cref="FieldWorkDispatchDialog"/> for a Scheduled or Dispatched one. Where the host registers no client (MAUI), it
/// says the page is unavailable. XD01-645: a Completed order shows its BoQ lines and, to a supervisor, its inspection
/// (<see cref="FieldWorkInspectionPanel"/>).
/// </summary>
public sealed partial class FieldWorkDispatch
{
    public const int PageSize = 25;

    /// <summary>The state filters offered, <c>""</c> meaning every state.</summary>
    private static readonly string[] StatusFilters = [FieldWorkStatus.Scheduled, FieldWorkStatus.Dispatched, FieldWorkStatus.Completed, ""];

    private enum PageState { Loading, Loaded, Failed, Unavailable }

    [Inject] private IServiceProvider ServiceProvider { get; set; } = null!;
    [Inject] private ILogger<FieldWorkDispatch> Logger { get; set; } = null!;

    private IFieldWorkDispatchClient? _client;
    private PageState _state = PageState.Loading;
    private string _status = FieldWorkStatus.Scheduled;
    private int _page = 1;
    private int _total;
    private List<FieldWorkOrderSummary> _orders = [];
    private FieldWorkOrderSummary? _selected;
    private Guid _organizationId;
    private bool _showDialog;
    private string? _notice;
    private Dictionary<string, string> _technicianNames = new(StringComparer.Ordinal);
    private Dictionary<Guid, string> _contractorNames = [];

    private bool HasNextPage => _page * PageSize < _total;

    private string PageInfo => string.Format(CultureInfo.CurrentCulture, L["fieldWorkDispatch.pageInfo"], _page, Math.Max(1, (_total + PageSize - 1) / PageSize), _total);

    protected override async Task OnInitializedAsync()
    {
        _client = ServiceProvider.GetService<IFieldWorkDispatchClient>();
        if (_client is null)
        {
            _state = PageState.Unavailable;
            return;
        }

        var authorization = ServiceProvider.GetService<IGeoAuthorizationService>();
        if (authorization is not null)
            _organizationId = (await authorization.GetAuthorizationContextAsync()).OrganizationId ?? Guid.Empty;

        await LoadNamesAsync();
        await LoadAsync();
    }

    /// <summary>Names for the contractor and technician ids the orders carry, from the contracted users; ids stay as they are without them.</summary>
    private async Task LoadNamesAsync()
    {
        var administration = ServiceProvider.GetService<IScopedRoleAdministrationClient>();
        if (administration is null || _organizationId == Guid.Empty) return;

        try
        {
            var users = await administration.GetContractedUsersAsync(_organizationId);
            foreach (var user in users)
            {
                if (!string.IsNullOrWhiteSpace(user.ExternalObjectId))
                    _technicianNames[user.ExternalObjectId] = user.DisplayName;
                if (!string.IsNullOrWhiteSpace(user.OrganizationName))
                    _contractorNames[user.OrganizationId] = user.OrganizationName;
            }
        }
        catch (Exception ex) when (ex is ScopedRoleAdministrationException or HttpRequestException)
        {
            Logger.LogInformation(ex, "Contracted users unavailable; field-work orders show raw ids");
        }
    }

    private string ContractorName(Guid? id) =>
        id is { } value ? _contractorNames.GetValueOrDefault(value, value.ToString()) : "—";

    private string TechnicianName(string? objectId) =>
        string.IsNullOrEmpty(objectId) ? "—" : _technicianNames.GetValueOrDefault(objectId, objectId);

    private async Task LoadAsync()
    {
        if (_client is null) return;

        _state = PageState.Loading;
        try
        {
            var page = await _client.GetOrdersAsync(string.IsNullOrEmpty(_status) ? null : _status, _page, PageSize);
            _orders = [.. page.Items];
            _total = page.TotalCount;
            _selected = _selected is null ? null : _orders.Find(o => string.Equals(o.Id, _selected.Id, StringComparison.Ordinal));
            _state = PageState.Loaded;
        }
        catch (HttpRequestException ex)
        {
            Logger.LogWarning(ex, "Failed to load the field-work orders");
            _state = PageState.Failed;
        }
    }

    private async Task OnStatusChangedAsync(ChangeEventArgs e)
    {
        _status = e.Value?.ToString() ?? string.Empty;
        _page = 1;
        _selected = null;
        _notice = null;
        await LoadAsync();
    }

    private async Task PreviousAsync()
    {
        if (_page <= 1) return;
        _page--;
        await LoadAsync();
    }

    private async Task NextAsync()
    {
        if (!HasNextPage) return;
        _page++;
        await LoadAsync();
    }

    private void Select(FieldWorkOrderSummary order)
    {
        _selected = order;
        _notice = null;
    }

    private async Task OnDispatchedAsync()
    {
        _showDialog = false;
        _notice = L["fieldWorkDispatch.dispatched"];
        var dispatched = _selected?.Id;
        await LoadAsync();
        if (_selected is null && dispatched is not null)
            _notice = L["fieldWorkDispatch.dispatchedMoved"];
    }

    /// <summary>XD01-645: an inspected order shows what was posted; it leaves the Completed list on the reload.</summary>
    private Task OnInspectedAsync(FieldWorkInspectionOutcome outcome)
    {
        _notice = string.Format(
            CultureInfo.CurrentCulture, L["fieldWorkInspection.inspected"], outcome.TotalUs, outcome.TotalBrl, outcome.PostingCount);
        return LoadAsync();
    }

    private string StatusLabel(string status) => string.IsNullOrEmpty(status) ? L["fieldWorkDispatch.allStates"] : status;

    private static bool IsDispatchable(FieldWorkOrderSummary order) =>
        order.Status is FieldWorkStatus.Scheduled or FieldWorkStatus.Dispatched;
}
