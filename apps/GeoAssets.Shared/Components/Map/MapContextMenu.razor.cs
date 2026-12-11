using System.Text.Json;
using GeoAssets.Shared.Services.FeatureActions;
using GeoAssets.Workflow.Registry;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Shared.Components.Map;

public partial class MapContextMenu
{
    [Parameter] public bool Visible { get; set; }
    [Parameter] public double X { get; set; }
    [Parameter] public double Y { get; set; }
    [Parameter] public bool ShowSave { get; set; }

    /// <summary>Whether the active entry may save changes (XD01-495): a silo without write access may not.</summary>
    [Parameter] public bool CanEdit { get; set; } = true;

    /// <summary>Whether the active entry may delete features (XD01-495).</summary>
    [Parameter] public bool CanDelete { get; set; } = true;

    /// <summary>The right-clicked feature, whose kernel feature actions the menu lists (XD01-370).</summary>
    [Parameter] public string? FeatureId { get; set; }

    [Parameter] public EventCallback OnEdit { get; set; }
    [Parameter] public EventCallback OnSave { get; set; }
    [Parameter] public EventCallback OnDelete { get; set; }
    [Parameter] public EventCallback OnClose { get; set; }

    /// <summary>A feature action the user chose; the menu closes after it.</summary>
    [Parameter] public EventCallback<FeatureActionDescriptor> OnFeatureAction { get; set; }

    [Inject] private IFeatureActionsClient FeatureActions { get; set; } = null!;

    /// <summary>The host's links on a feature (XD01-642, e.g. MAUI's pole census); none on a host that registers none.</summary>
    [Inject] private IEnumerable<IFeatureLinkProvider> LinkProviders { get; set; } = [];

    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private ILogger<MapContextMenu> Logger { get; set; } = null!;

    private FeatureActionsState _actionsState = FeatureActionsState.Idle;
    private IReadOnlyList<FeatureActionDescriptor> _actions = [];
    private List<FeatureLink> _links = [];
    private string? _loadedFor;
    private CancellationTokenSource? _loading;

    /// <summary>
    /// Loads the feature's actions each time the menu opens on a feature. The base items stay usable meanwhile and after a
    /// failure, which only shows a muted "unavailable" line.
    /// </summary>
    protected override async Task OnParametersSetAsync()
    {
        if (!Visible || string.IsNullOrEmpty(FeatureId))
        {
            CancelLoading();
            _loadedFor = null;
            _actionsState = FeatureActionsState.Idle;
            _actions = [];
            _links = [];
            return;
        }

        if (string.Equals(_loadedFor, FeatureId, StringComparison.Ordinal)) return;

        _loadedFor = FeatureId;
        _actions = [];
        _links = [];
        _actionsState = FeatureActionsState.Loading;
        CancelLoading();
        var loading = _loading = new CancellationTokenSource();

        await LoadLinksAsync(FeatureId, loading.Token);

        try
        {
            _actions = await FeatureActions.GetActionsAsync(FeatureId, loading.Token);
            _actionsState = FeatureActionsState.Loaded;
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested)
        {
            // The menu closed or moved to another feature; that load owns the state now.
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or NotSupportedException)
        {
            LogActionsUnavailable(Logger, FeatureId, ex);
            _actionsState = FeatureActionsState.Failed;
        }
    }

    /// <summary>Each provider's links; one that fails is left out (and logged), never the menu.</summary>
    private async Task LoadLinksAsync(string featureId, CancellationToken ct)
    {
        foreach (var provider in LinkProviders)
        {
            try
            {
                _links.AddRange(await provider.GetLinksAsync(featureId, ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException)
            {
                LogLinksUnavailable(Logger, featureId, ex);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) CancelLoading();
        base.Dispose(disposing);
    }

    private void CancelLoading()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
    }

    private async Task HandleEdit()   { await OnEdit.InvokeAsync();   await OnClose.InvokeAsync(); }
    private async Task HandleSave()   { await OnSave.InvokeAsync();   await OnClose.InvokeAsync(); }
    private async Task HandleDelete() { await OnDelete.InvokeAsync(); await OnClose.InvokeAsync(); }
    private Task HandleClose()  => OnClose.InvokeAsync();

    private async Task HandleFeatureAction(FeatureActionDescriptor action)
    {
        await OnFeatureAction.InvokeAsync(action);
        await OnClose.InvokeAsync();
    }

    private async Task HandleLink(FeatureLink link)
    {
        await OnClose.InvokeAsync();
        Navigation.NavigateTo(link.Href);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A host's links on {FeatureId} could not be loaded; the context menu leaves them out")]
    private static partial void LogLinksUnavailable(ILogger logger, string featureId, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The feature actions of {FeatureId} could not be loaded; the context menu shows its base items only")]
    private static partial void LogActionsUnavailable(ILogger logger, string featureId, Exception ex);
}
