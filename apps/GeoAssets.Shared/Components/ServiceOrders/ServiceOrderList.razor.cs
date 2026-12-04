using GeoAssets.Identity.Authorization.Services;
using GeoAssets.Shared.Services.SharedUse;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rules;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Shared.Components.ServiceOrders;

public partial class ServiceOrderList
{
    [Parameter] public string? SelectedOrderId { get; set; }

    /// <summary>
    /// The viewer. When given, the list also holds the orders other organizations dispatched to
    /// the viewer's organization (XD01-316), which the ordinary list — narrowed to the viewer's
    /// own organization by the store — does not contain.
    /// </summary>
    [Parameter] public WorkflowPrincipal? Principal { get; set; }
    [Parameter] public EventCallback<IServiceOrder> OnOrderSelected { get; set; }
    [Parameter] public EventCallback OnCreateRequested { get; set; }

    /// <summary>The viewer's cross-organization entitlements (XD01-329): an order of an organization they name shows its owner.</summary>
    [Parameter] public CrossOrgEntitlementsDto? Entitlements { get; set; }

    /// <summary>
    /// Raised after the list reloads on a store change (not on its first load), so the page can refresh the viewer's
    /// entitlements with it (XD01-329).
    /// </summary>
    [Parameter] public EventCallback OnReloaded { get; set; }

    private static readonly string[] _statuses =
    [
        ServiceOrderStatus.Draft, ServiceOrderStatus.Pending, ServiceOrderStatus.InProgress,
        ServiceOrderStatus.OnHold, ServiceOrderStatus.Completed, ServiceOrderStatus.Cancelled,
    ];

    private List<IServiceOrder> _all = [];
    private List<IServiceOrder> _filtered = [];
    private string _searchQuery = string.Empty;
    private string _statusFilter = string.Empty;
    private bool _loadFailed;
    private List<string> _unavailableSources = [];

    [Inject] private IServiceProvider ServiceProvider { get; set; } = null!;

    protected override Task OnInitializedAsync()
    {
        Repository.OrderAdded        += OnChanged;
        Repository.OrderUpdated      += OnChanged;
        Repository.OrderStatusChanged += OnStatusChanged;
        Repository.OrderDeleted      += OnDeleted;
        return RefreshListAsync();
    }

    private void OnChanged(object? _, IServiceOrder __) => _ = ReloadAndRenderAsync();
    private void OnStatusChanged(object? _, (IServiceOrder Order, string Previous) __) => _ = ReloadAndRenderAsync();
    private void OnDeleted(object? _, string __) => _ = ReloadAndRenderAsync();

    private Task ReloadAndRenderAsync() =>
        InvokeAsync(async () =>
        {
            await RefreshListAsync();
            await OnReloaded.InvokeAsync();
            StateHasChanged();
        });

    /// <summary>
    /// A failed read — one of the hosts the orders come from down or refusing the caller (XD01-568) — keeps the page up:
    /// it is logged as a warning and the list says it could not be loaded; the next store change reloads it. A read that
    /// reached only some of them (XD01-578) lists their orders and names the others, as the host's
    /// <see cref="IWorkflowSourceAvailability"/> reports them (none in a host without one).
    /// </summary>
    private async Task RefreshListAsync()
    {
        try
        {
            var own = await Repository.GetAllAsync();
            var received = ServiceOrderInbox.OrganizationOf(Principal) is { } organizationId
                ? await Repository.GetDispatchedToAsync(organizationId, DispatchTargetType.Organization)
                : [];
            _all = ServiceOrderInbox.Merge(own, received);
            _loadFailed = false;
            _unavailableSources = UnavailableSources();
        }
        catch (Exception ex)
        {
            LogLoadFailed(Logger, ex);
            _loadFailed = true;
            _unavailableSources = [];
        }

        ApplyFilters();
    }

    private List<string> UnavailableSources() =>
        ServiceProvider.GetService<IWorkflowSourceAvailability>()?.Unavailable
            .Where(source => source.Read == WorkflowSourceRead.ServiceOrders)
            .Select(source => source.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList() ?? [];

    private void ApplyFilters()
    {
        IEnumerable<IServiceOrder> query = _all;

        if (!string.IsNullOrEmpty(_searchQuery))
            query = query.Where(o => o.Title.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrEmpty(_statusFilter))
            query = query.Where(o => string.Equals(o.Status, _statusFilter, StringComparison.Ordinal));

        _filtered = [.. query.OrderByDescending(o => o.CreatedAt)];
    }

    private Task OnSearch(string query)
    {
        _searchQuery = query;
        ApplyFilters();
        return Task.CompletedTask;
    }

    private void OnStatusFilter(ChangeEventArgs e)
    {
        _statusFilter = e.Value?.ToString() ?? string.Empty;
        ApplyFilters();
    }

    private Task SelectOrder(IServiceOrder order) => OnOrderSelected.InvokeAsync(order);

    private Task RequestCreate() => OnCreateRequested.InvokeAsync();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Repository.OrderAdded        -= OnChanged;
            Repository.OrderUpdated      -= OnChanged;
            Repository.OrderStatusChanged -= OnStatusChanged;
            Repository.OrderDeleted      -= OnDeleted;
        }
        base.Dispose(disposing);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not load the service orders; the list shows none until it reloads.")]
    private static partial void LogLoadFailed(ILogger logger, Exception ex);
}
