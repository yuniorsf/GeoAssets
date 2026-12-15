using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Shared.Components.ServiceOrders;

/// <summary>
/// Dispatches an order to a user, group or organization. Since XD01-684 the recipient is picked by name from the host's
/// identity repositories (<see cref="IUserRepository"/>, <see cref="IGroupRepository"/>, <see cref="IOrganizationRepository"/>,
/// each optional); entering the id by hand stays available, and is the only way when the host has no repository for the
/// chosen kind, it fails or it lists nobody.
/// </summary>
public partial class ServiceOrderDispatchDialog
{
    [Inject] private IServiceProvider ServiceProvider { get; set; } = null!;
    [Inject] private ILogger<ServiceOrderDispatchDialog> Logger { get; set; } = null!;

    [Parameter] public bool Visible { get; set; }
    [Parameter] public EventCallback<(string TargetId, DispatchTargetType TargetType, string? Note)> OnConfirm { get; set; }
    [Parameter] public EventCallback OnCancel { get; set; }

    private DispatchTargetType _targetType = DispatchTargetType.User;
    private string _targetId = string.Empty;
    private string _note = string.Empty;

    private bool _wasVisible;
    private bool _loading;
    private bool _loadFailed;
    private bool _hasSource;
    private bool _manualRequested;
    private IReadOnlyList<DispatchCandidate> _candidates = [];

    /// <summary>The id is typed by hand: asked for, or there is nobody to pick from.</summary>
    private bool IsManual => _manualRequested || _candidates.Count == 0;

    protected override async Task OnParametersSetAsync()
    {
        var opening = Visible && !_wasVisible;
        _wasVisible = Visible;
        if (opening) await LoadCandidatesAsync();
    }

    private async Task OnTargetTypeChangedAsync(ChangeEventArgs e)
    {
        if (!Enum.TryParse<DispatchTargetType>(e.Value as string, out var targetType) || targetType == _targetType) return;

        _targetType = targetType;
        _targetId = string.Empty;
        await LoadCandidatesAsync();
    }

    private void OnTargetPicked(ChangeEventArgs e) => _targetId = e.Value as string ?? string.Empty;

    private void OnManualChanged(ChangeEventArgs e)
    {
        _manualRequested = e.Value is true;
        _targetId = string.Empty;
    }

    private async Task LoadCandidatesAsync()
    {
        _loading = true;
        _loadFailed = false;
        _candidates = [];
        try
        {
            _candidates = await CandidatesAsync(_targetType);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to load the {TargetType} dispatch recipients", _targetType);
            _loadFailed = true;
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task<IReadOnlyList<DispatchCandidate>> CandidatesAsync(DispatchTargetType targetType)
    {
        _hasSource = false;
        IEnumerable<DispatchCandidate> candidates;
        switch (targetType)
        {
            case DispatchTargetType.User when ServiceProvider.GetService<IUserRepository>() is { } users:
                _hasSource = true;
                candidates = (await users.GetAllAsync()).Select(u => new DispatchCandidate(
                    u.Id.ToString(), string.IsNullOrWhiteSpace(u.DisplayName) ? u.Email : u.DisplayName));
                break;
            case DispatchTargetType.Group when ServiceProvider.GetService<IGroupRepository>() is { } groups:
                _hasSource = true;
                candidates = (await groups.GetAllAsync()).Select(g => new DispatchCandidate(g.Id.ToString(), g.Name));
                break;
            case DispatchTargetType.Organization when ServiceProvider.GetService<IOrganizationRepository>() is { } organizations:
                _hasSource = true;
                candidates = (await organizations.GetAllAsync()).Select(o => new DispatchCandidate(o.Id.ToString(), o.Name));
                break;
            default:
                return [];
        }

        return [.. candidates
            .Where(c => !string.IsNullOrWhiteSpace(c.Label))
            .OrderBy(c => c.Label, StringComparer.CurrentCultureIgnoreCase)];
    }

    private async Task Confirm()
    {
        if (string.IsNullOrWhiteSpace(_targetId)) return;

        await OnConfirm.InvokeAsync((_targetId, _targetType, string.IsNullOrWhiteSpace(_note) ? null : _note));
        _targetId = string.Empty;
        _note     = string.Empty;
    }

    private Task Cancel() => OnCancel.InvokeAsync();

    private sealed record DispatchCandidate(string Id, string Label);
}
